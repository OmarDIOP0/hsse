using System.Globalization;
using HSSE.Data;
using HSSE.Domain;
using HSSE.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services.Reports;

public sealed record Kpi(string Key, string Label, string Icon, string Value, string? Hint, bool Danger = false, string? Url = null);

public sealed record ChartPoint(string Label, double Value, string? Detail = null);

public sealed record OverdueRow(int DocumentId, string Code, string Title, string Department, WorkflowStage Stage, string? Assignee,
    DateTime DueAt, double DaysLate);

public sealed record StageDelay(WorkflowStage Stage, double AverageDays, int SlaDays, int Count);

public sealed class DashboardData
{
    public required IReadOnlyList<Kpi> Kpis { get; init; }
    public required IReadOnlyList<ChartPoint> PublicationsByMonth { get; init; }
    public required IReadOnlyList<ChartPoint> SignatureRateByDepartment { get; init; }
    public required IReadOnlyList<ChartPoint> StatusBreakdown { get; init; }
    public required IReadOnlyList<StageDelay> StageDelays { get; init; }
    public required IReadOnlyList<OverdueRow> Overdue { get; init; }
    public required DateTime GeneratedAt { get; init; }
}

/// <summary>
/// Tableau de bord de pilotage : indicateurs et séries calculés à la demande depuis la base (pas de cache : « temps réel »).
/// Filtrable par département propriétaire.
/// </summary>
public sealed class DashboardService(AppDbContext db, ISettingsService settings)
{
    private static readonly DocumentStatus[] InReview =
        [DocumentStatus.Submitted, DocumentStatus.LineValidation, DocumentStatus.HsseReview, DocumentStatus.FinalApproval];

    public async Task<DashboardData> BuildAsync(string? departmentCode, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var documents = db.Documents.AsNoTracking();
        if (!string.IsNullOrEmpty(departmentCode)) documents = documents.Where(d => d.Department!.Code == departmentCode);
        var ids = documents.Select(d => d.Id);

        // ----- Indicateurs
        var published = await documents.CountAsync(d => d.CurrentVersionId != null && d.Status != DocumentStatus.Archived, ct);
        var inReview = await documents.CountAsync(d => InReview.Contains(d.Status), ct);
        var overdueSteps = await db.WorkflowSteps.AsNoTracking()
            .Where(s => s.CompletedAt == null && s.DueAt != null && s.DueAt < now && ids.Contains(s.DocumentId)
                        && s.Document!.Status != DocumentStatus.Archived)
            .Select(s => new
            {
                s.DocumentId, s.Document!.Code, s.Document.Title, Department = s.Document.Department!.Name, s.Stage,
                Assignee = s.Assignee != null ? s.Assignee.FirstName + " " + s.Assignee.LastName : null, DueAt = s.DueAt!.Value,
            })
            .ToListAsync(ct);
        var expiringSoon = await documents.CountAsync(d => d.Status == DocumentStatus.Published && d.ExpiresAt != null
                                                           && d.ExpiresAt < now.AddDays(30), ct);

        // Signatures des versions en vigueur.
        var signatures = await db.ReadSignatures.AsNoTracking()
            .Where(s => ids.Contains(s.Campaign!.DocumentId) && s.Campaign.VersionId == s.Campaign.Document!.CurrentVersionId
                        && s.Campaign.Document.Status != DocumentStatus.Archived)
            .Select(s => new { Department = s.Campaign!.Document!.Department!.Name, Signed = s.Status == SignatureStatus.Signed })
            .ToListAsync(ct);
        var rate = signatures.Count == 0 ? (double?)null : 100.0 * signatures.Count(s => s.Signed) / signatures.Count;

        var filter = string.IsNullOrEmpty(departmentCode) ? "" : $"&dept={Uri.EscapeDataString(departmentCode)}";
        var kpis = new List<Kpi>
        {
            new("published", "Documents publiés", "book-open", N(published), "en vigueur", Url: $"/documents?statut=en-vigueur{filter}"),
            new("review", "En validation", "hourglass", N(inReview), "dans le circuit", Url: $"/documents?statut=en-validation{filter}"),
            new("late", "En retard SLA", "octagon-alert", N(overdueSteps.Count), overdueSteps.Count == 0 ? "aucun retard" : "étapes à relancer",
                Danger: overdueSteps.Count > 0),
            new("signature", "Taux de signature", "signature", rate is null ? "—" : $"{Math.Round(rate.Value)} %",
                $"{signatures.Count(s => s.Signed)} / {signatures.Count} lectures"),
            new("expiring", "Expirent < 30 j", "calendar-clock", N(expiringSoon), "ou déjà expirés", Danger: expiringSoon > 0,
                Url: $"/documents?statut=a-reviser{filter}"),
        };

        // ----- Publications par mois (12 derniers mois, heure de Dakar)
        var since = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(-11);
        var publishedDates = await db.DocumentVersions.AsNoTracking()
            .Where(v => v.PublishedAt != null && v.PublishedAt >= since && ids.Contains(v.DocumentId))
            .Select(v => v.PublishedAt!.Value).ToListAsync(ct);
        var months = Enumerable.Range(0, 12).Select(i => since.AddMonths(i)).ToList();
        var byMonth = months.Select(m => new ChartPoint(
            m.ToString("MMM yy", DakarTime.French).Replace(".", ""),
            publishedDates.Count(p => p.Year == m.Year && p.Month == m.Month),
            m.ToString("MMMM yyyy", DakarTime.French))).ToList();

        // ----- Taux de signature par département (classé)
        var byDepartment = signatures.GroupBy(s => s.Department)
            .Select(g => new ChartPoint(g.Key, Math.Round(100.0 * g.Count(s => s.Signed) / g.Count(), 1), $"{g.Count(s => s.Signed)} / {g.Count()} lectures"))
            .OrderByDescending(p => p.Value).ToList();

        // ----- Répartition par statut
        var statuses = await documents.GroupBy(d => d.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var breakdown = statuses.OrderByDescending(s => s.Count)
            .Select(s => new ChartPoint(Labels.Status(s.Key), s.Count, s.Key.ToString())).ToList();

        // ----- Délai moyen par étape (étapes terminées sur 12 mois)
        var completed = await db.WorkflowSteps.AsNoTracking()
            .Where(s => s.CompletedAt != null && s.CompletedAt >= since && ids.Contains(s.DocumentId)
                        && (s.Stage == WorkflowStage.LineValidation || s.Stage == WorkflowStage.HsseReview || s.Stage == WorkflowStage.FinalApproval))
            .Select(s => new { s.Stage, s.StartedAt, CompletedAt = s.CompletedAt!.Value })
            .ToListAsync(ct);
        var slas = new Dictionary<WorkflowStage, int>
        {
            [WorkflowStage.LineValidation] = await settings.GetIntAsync(SettingKeys.SlaLineValidationDays, 3, ct),
            [WorkflowStage.HsseReview] = await settings.GetIntAsync(SettingKeys.SlaHsseReviewDays, 3, ct),
            [WorkflowStage.FinalApproval] = await settings.GetIntAsync(SettingKeys.SlaFinalApprovalDays, 2, ct),
        };
        var delays = slas.Keys.Select(stage =>
        {
            var steps = completed.Where(s => s.Stage == stage).ToList();
            var average = steps.Count == 0 ? 0 : steps.Average(s => (s.CompletedAt - s.StartedAt).TotalDays);
            return new StageDelay(stage, Math.Round(average, 1), slas[stage], steps.Count);
        }).ToList();

        return new DashboardData
        {
            Kpis = kpis,
            PublicationsByMonth = byMonth,
            SignatureRateByDepartment = byDepartment,
            StatusBreakdown = breakdown,
            StageDelays = delays,
            Overdue = overdueSteps
                .Select(s => new OverdueRow(s.DocumentId, s.Code, s.Title, s.Department, s.Stage, s.Assignee, s.DueAt,
                    Math.Round((now - s.DueAt).TotalDays, 1)))
                .OrderByDescending(r => r.DaysLate).ToList(),
            GeneratedAt = now,
        };
    }

    private static string N(int value) => value.ToString("N0", DakarTime.French);
}
