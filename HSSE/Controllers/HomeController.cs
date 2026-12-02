using System.Globalization;
using HSSE.Data;
using HSSE.Domain;
using HSSE.Infrastructure;
using HSSE.Services;
using HSSE.Services.Auth;
using HSSE.Services.Documents;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Controllers;

[Authorize]
public sealed class HomeController(AppDbContext db, CurrentUser user, DocumentAccess access) : Controller
{
    [HttpGet("/")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var dakar = DakarTime.Now;
        var department = User.Get(AppClaims.Department);

        return View(new HomeViewModel
        {
            Greeting = dakar.Hour is >= 5 and < 18 ? "Bonjour" : "Bonsoir",
            FirstName = User.Get(AppClaims.FirstName),
            Subtitle = string.IsNullOrEmpty(department) ? "Terminal à conteneurs" : $"Terminal à conteneurs · {department}",
            TodayLabel = dakar.ToString("dddd d MMMM", DakarTime.French),
            Folders = await FoldersAsync(ct),
            ToSign = await ToSignAsync(ct),
            Tasks = await TasksAsync(now, ct),
            Recent = await RecentAsync(ct),
            Now = now,
        });
    }

    /// <summary>Documents en vigueur et taux de signature des campagnes, par département.</summary>
    private async Task<IReadOnlyList<FolderCard>> FoldersAsync(CancellationToken ct)
    {
        var departments = await db.Departments.AsNoTracking().OrderBy(d => d.Name)
            .Select(d => new { d.Id, d.Code, d.Name, d.Icon, d.Color }).ToListAsync(ct);
        var published = await db.Documents.AsNoTracking()
            .Where(d => d.CurrentVersionId != null && d.Status != DocumentStatus.Archived)
            .GroupBy(d => d.DepartmentId)
            .Select(g => new { DepartmentId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.DepartmentId, x => x.Count, ct);
        var signatures = await db.ReadSignatures.AsNoTracking()
            .GroupBy(s => s.Campaign!.Document!.DepartmentId)
            .Select(g => new { DepartmentId = g.Key, Total = g.Count(), Signed = g.Count(s => s.Status == SignatureStatus.Signed) })
            .ToDictionaryAsync(x => x.DepartmentId, ct);

        return departments
            .Select(d =>
            {
                var rate = signatures.TryGetValue(d.Id, out var s) && s.Total > 0 ? (int)Math.Round(100.0 * s.Signed / s.Total) : 0;
                return new FolderCard(d.Code, d.Name, d.Icon, LibraryService.ToneOf(d.Color), published.GetValueOrDefault(d.Id), rate);
            })
            .OrderByDescending(f => f.DocumentCount).ThenBy(f => f.Name)
            .ToList();
    }

    private async Task<IReadOnlyList<ToSignCard>> ToSignAsync(CancellationToken ct) =>
        await db.ReadSignatures.AsNoTracking()
            .Where(s => s.UserId == user.Id && s.Status == SignatureStatus.Pending && s.Campaign!.Status == CampaignStatus.Active
                        && s.Campaign.Document!.Status != DocumentStatus.Archived)
            .OrderBy(s => s.Campaign!.DueAt)
            .Select(s => new ToSignCard(s.Campaign!.DocumentId, s.Campaign.Document!.Title, s.Campaign.Document.DocumentType!.Code,
                s.Campaign.Version!.Number, s.Campaign.Document.Department!.Name, s.Campaign.DueAt,
                s.Campaign.Signatures.Count(x => x.Status == SignatureStatus.Signed), s.Campaign.Signatures.Count))
            .Take(12)
            .ToListAsync(ct);

    private async Task<IReadOnlyList<TaskItem>> TasksAsync(DateTime now, CancellationToken ct)
    {
        var tasks = new List<TaskItem>();
        var hsse = user.Is(Roles.HsseReviewer);
        var approver = user.Is(Roles.Approver);

        // Étapes de validation qui m'attendent : assignées, par délégation, ou au pool de mon rôle.
        var delegators = await db.Delegations
            .Where(x => x.ToUserId == user.Id && x.RevokedAt == null && x.StartsAt <= now && x.EndsAt > now)
            .Select(x => x.FromUserId).ToListAsync(ct);
        var steps = await db.WorkflowSteps.AsNoTracking()
            .Where(s => s.CompletedAt == null && s.Stage != WorkflowStage.Submission && s.Document!.Status != DocumentStatus.Archived
                        && s.Version!.AuthorId != user.Id
                        && (s.AssigneeId == user.Id
                            || (s.AssigneeId != null && delegators.Contains(s.AssigneeId))
                            || (s.AssigneeId == null && ((hsse && s.Stage == WorkflowStage.HsseReview) || (approver && s.Stage == WorkflowStage.FinalApproval)))))
            .OrderBy(s => s.DueAt)
            .Select(s => new { s.DocumentId, s.Document!.Title, s.Stage, s.DueAt, s.Version!.Number })
            .ToListAsync(ct);
        tasks.AddRange(steps.Select(s => new TaskItem(s.DocumentId, s.Title, $"{Labels.Stage(s.Stage)} · v{s.Number}",
            s.DueAt is { } due && due < now ? "danger" : "review", s.DueAt is { } d ? (d < now ? $"En retard depuis {DakarTime.Relative(d, now).Replace("il y a ", "")}" : $"Échéance {DakarTime.ShortDay(d)}") : null,
            "list-checks", $"/documents/{s.DocumentId}/validation")));

        // Mes brouillons et documents renvoyés pour modifications.
        var drafts = await db.DocumentVersions.AsNoTracking()
            .Where(v => v.AuthorId == user.Id && (v.Status == DocumentStatus.Draft || v.Status == DocumentStatus.ChangesRequested)
                        && v.Document!.Status != DocumentStatus.Archived)
            .OrderByDescending(v => v.UpdatedAt ?? v.CreatedAt)
            .Select(v => new { v.DocumentId, v.Document!.Title, v.Status, v.Number })
            .Take(10).ToListAsync(ct);
        tasks.AddRange(drafts.Select(v => new TaskItem(v.DocumentId, v.Title,
            v.Status == DocumentStatus.ChangesRequested ? $"Modifications demandées · v{v.Number}" : $"Brouillon à terminer · v{v.Number}",
            v.Status == DocumentStatus.ChangesRequested ? "sign" : "draft", null, "pen-line", $"/documents/{v.DocumentId}/editer")));

        // Mes documents à réviser (expirés ou expirant sous 30 jours).
        var soon = now.AddDays(30);
        var toReview = await db.Documents.AsNoTracking()
            .Where(d => d.OwnerId == user.Id && d.CurrentVersionId != null && d.Status == DocumentStatus.Published
                        && d.ExpiresAt != null && d.ExpiresAt < soon)
            .OrderBy(d => d.ExpiresAt)
            .Select(d => new { d.Id, d.Title, d.ExpiresAt })
            .ToListAsync(ct);
        tasks.AddRange(toReview.Select(d => new TaskItem(d.Id, d.Title, "À réviser",
            d.ExpiresAt < now ? "danger" : "sign",
            d.ExpiresAt < now ? $"Expiré {DakarTime.Relative(d.ExpiresAt!.Value, now)}" : $"Expire {DakarTime.Relative(d.ExpiresAt!.Value, now)}",
            "calendar-clock", $"/documents/{d.Id}")));

        return tasks;
    }

    /// <summary>Derniers documents consultés (journal d'audit), dans la limite de ce qui est encore visible.</summary>
    private async Task<IReadOnlyList<RecentItem>> RecentAsync(CancellationToken ct)
    {
        var viewed = await db.AuditLogs.AsNoTracking()
            .Where(a => a.UserId == user.Id && a.Action == AuditActions.DocumentViewed && a.EntityId != null)
            .GroupBy(a => a.EntityId!)
            .Select(g => new { Id = g.Key, At = g.Max(a => a.OccurredAt) })
            .OrderByDescending(x => x.At)
            .Take(6)
            .ToListAsync(ct);
        if (viewed.Count == 0) return [];

        var ids = viewed.Select(v => int.Parse(v.Id, CultureInfo.InvariantCulture)).ToList();
        var visible = await access.VisibleAsync(db.Documents.AsNoTracking().Where(d => ids.Contains(d.Id)), ct);
        var docs = await visible.Select(d => new { d.Id, d.Title, d.Code, Icon = d.DocumentType!.Icon }).ToListAsync(ct);
        return viewed
            .Select(v => (View: v, Doc: docs.FirstOrDefault(d => d.Id.ToString(CultureInfo.InvariantCulture) == v.Id)))
            .Where(x => x.Doc is not null)
            .Select(x => new RecentItem(x.Doc!.Id, x.Doc.Title, x.Doc.Code, x.Doc.Icon, x.View.At))
            .ToList();
    }
}
