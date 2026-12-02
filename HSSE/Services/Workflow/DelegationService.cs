using HSSE.Data;
using HSSE.Domain;
using HSSE.Infrastructure;
using HSSE.Services.Documents;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services.Workflow;

public sealed record DelegationRow(int Id, string OtherName, WorkflowStage? Stage, DateTime StartsAt, DateTime EndsAt, string? Reason,
    bool Revoked, bool Given)
{
    public bool IsActive(DateTime now) => !Revoked && StartsAt <= now && now < EndsAt;
    public bool IsPast(DateTime now) => Revoked || EndsAt <= now;
}

public sealed record DelegationCandidate(string Id, string Name, IReadOnlyList<WorkflowStage> Stages);

/// <summary>
/// Délégation des validations pendant une absence : le délégué reçoit les nouvelles étapes et peut traiter celles en cours,
/// toujours tracées « pour le compte de ». Il doit détenir le rôle de l'étape déléguée.
/// </summary>
public sealed class DelegationService(AppDbContext db, CurrentUser user, NotificationService notifications, AuditService audit)
{
    private static readonly WorkflowStage[] Stages = [WorkflowStage.LineValidation, WorkflowStage.HsseReview, WorkflowStage.FinalApproval];

    public IReadOnlyList<WorkflowStage> MyStages() => Stages.Where(s => user.Is(WorkflowService.RoleOf(s))).ToList();

    public async Task<IReadOnlyList<DelegationRow>> MineAsync(CancellationToken ct = default)
    {
        var rows = await db.Delegations.AsNoTracking()
            .Where(d => d.FromUserId == user.Id || d.ToUserId == user.Id)
            .OrderByDescending(d => d.StartsAt)
            .Select(d => new
            {
                d.Id, d.FromUserId, d.Stage, d.StartsAt, d.EndsAt, d.Reason, d.RevokedAt,
                From = d.FromUser!.FirstName + " " + d.FromUser.LastName,
                To = d.ToUser!.FirstName + " " + d.ToUser.LastName,
            })
            .Take(30).ToListAsync(ct);
        return rows.Select(r => new DelegationRow(r.Id, r.FromUserId == user.Id ? r.To : r.From, r.Stage, r.StartsAt, r.EndsAt,
            r.Reason, r.RevokedAt != null, r.FromUserId == user.Id)).ToList();
    }

    /// <summary>Personnes à qui déléguer : celles qui détiennent au moins un des rôles de validation de l'utilisateur.</summary>
    public async Task<IReadOnlyList<DelegationCandidate>> CandidatesAsync(CancellationToken ct = default)
    {
        var stages = MyStages();
        if (stages.Count == 0) return [];
        var roleNames = stages.Select(WorkflowService.RoleOf).ToList();
        var rows = await (from u in db.Users.AsNoTracking()
                          join ur in db.UserRoles on u.Id equals ur.UserId
                          join r in db.Roles on ur.RoleId equals r.Id
                          where u.IsActive && u.Id != user.Id && roleNames.Contains(r.Name!)
                          select new { u.Id, Name = u.FirstName + " " + u.LastName, Role = r.Name! })
            .ToListAsync(ct);
        return rows.GroupBy(r => (r.Id, r.Name))
            .Select(g => new DelegationCandidate(g.Key.Id, g.Key.Name,
                stages.Where(s => g.Any(x => x.Role == WorkflowService.RoleOf(s))).ToList()))
            .OrderBy(c => c.Name).ToList();
    }

    public async Task<OperationResult<Delegation>> CreateAsync(string? toUserId, WorkflowStage? stage, DateOnly? start, DateOnly? end,
        string? reason, CancellationToken ct = default)
    {
        var mine = MyStages();
        if (mine.Count == 0) return OperationResult<Delegation>.Denied("Vous n'avez pas de rôle de validation à déléguer.");
        if (stage is null || !mine.Contains(stage.Value)) return OperationResult<Delegation>.Fail("Choisissez l'étape à déléguer.");
        if (start is null || end is null) return OperationResult<Delegation>.Fail("Indiquez les dates de début et de fin.");
        if (end < start) return OperationResult<Delegation>.Fail("La date de fin précède la date de début.");
        if (end.Value.DayNumber - start.Value.DayNumber > 180) return OperationResult<Delegation>.Fail("Une délégation dure 6 mois au plus.");
        var today = DateOnly.FromDateTime(DakarTime.Now);
        if (end < today) return OperationResult<Delegation>.Fail("La période est déjà passée.");

        var candidate = (await CandidatesAsync(ct)).FirstOrDefault(c => c.Id == toUserId);
        if (candidate is null || !candidate.Stages.Contains(stage.Value))
            return OperationResult<Delegation>.Fail($"Le délégué doit avoir le rôle « {Roles.Label(WorkflowService.RoleOf(stage.Value))} ».");

        // Dakar = UTC+0 : les bornes de journée sont directement en UTC.
        var startsAt = start.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var endsAt = end.Value.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var overlap = await db.Delegations.AnyAsync(d => d.FromUserId == user.Id && d.RevokedAt == null
            && (d.Stage == null || d.Stage == stage) && d.StartsAt < endsAt && startsAt < d.EndsAt, ct);
        if (overlap) return OperationResult<Delegation>.Fail("Une délégation couvre déjà cette étape sur une partie de la période.");

        var delegation = new Delegation
        {
            FromUserId = user.Id, ToUserId = candidate.Id, Stage = stage, StartsAt = startsAt, EndsAt = endsAt,
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()[..Math.Min(400, reason.Trim().Length)],
        };
        db.Delegations.Add(delegation);

        await notifications.NotifyAsync([candidate.Id], new NotificationService.Message(
            NotificationType.WorkflowTask, NotificationSeverity.Info,
            $"{user.Name} vous délègue : {Labels.Stage(stage.Value).ToLowerInvariant()}",
            $"Du {DakarTime.LongDate(startsAt)} au {DakarTime.LongDate(endsAt.AddDays(-1))}.{(delegation.Reason is null ? "" : " " + delegation.Reason)}",
            "/"), ct);
        audit.Add(AuditActions.RightsChanged, $"Délégation « {Labels.Stage(stage.Value)} » à {candidate.Name}", nameof(Delegation), null,
            new { to = candidate.Id, startsAt, endsAt });
        await db.SaveChangesAsync(ct);
        return OperationResult<Delegation>.Success(delegation);
    }

    public async Task<OperationResult<Delegation>> RevokeAsync(int id, CancellationToken ct = default)
    {
        var delegation = await db.Delegations.Include(d => d.ToUser).FirstOrDefaultAsync(d => d.Id == id && d.FromUserId == user.Id, ct);
        if (delegation is null) return OperationResult<Delegation>.Fail("Délégation introuvable.");
        if (delegation.RevokedAt is not null || delegation.EndsAt <= DateTime.UtcNow)
            return OperationResult<Delegation>.Fail("Cette délégation est déjà terminée.");
        delegation.RevokedAt = DateTime.UtcNow;
        audit.Add(AuditActions.RightsChanged, $"Fin de la délégation à {delegation.ToUser!.FullName}", nameof(Delegation), delegation.Id);
        await db.SaveChangesAsync(ct);
        return OperationResult<Delegation>.Success(delegation);
    }
}
