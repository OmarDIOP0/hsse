using System.Globalization;
using HSSE.Data;
using HSSE.Domain;
using HSSE.Infrastructure;
using HSSE.Services;
using HSSE.Services.Workflow;
using Microsoft.EntityFrameworkCore;

namespace HSSE.BackgroundJobs;

/// <summary>
/// Alertes intelligentes calculées à partir des dates (pas de minuterie) : si le serveur dort (Render gratuit), le passage
/// suivant rattrape tout, et les clés de déduplication garantissent qu'une alerte n'est jamais envoyée deux fois.
/// <list type="bullet">
/// <item>Validation en retard (SLA dépassé) : la personne attendue, une fois par jour ; le propriétaire, une fois.</item>
/// <item>Document expirant dans 30 / 15 / 7 jours (paramétrable) ou expiré : le propriétaire et le contrôle documentaire.</item>
/// </list>
/// </summary>
public sealed class WorkflowAlerts(AppDbContext db, NotificationService notifications, ISettingsService settings)
{
    public async Task<int> RunAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        var created = 0;
        created += await OverdueStepsAsync(nowUtc, ct);
        created += await ExpiringDocumentsAsync(nowUtc, ct);
        await db.SaveChangesAsync(ct);
        return created;
    }

    private async Task<int> OverdueStepsAsync(DateTime now, CancellationToken ct)
    {
        var overdue = await db.WorkflowSteps.AsNoTracking()
            .Where(s => s.CompletedAt == null && s.DueAt != null && s.DueAt < now && s.Document!.Status != DocumentStatus.Archived)
            .Select(s => new { s.Id, s.DocumentId, s.Stage, s.AssigneeId, s.DueAt, s.Document!.Title, s.Document.OwnerId, s.Version!.Number, s.Version.AuthorId })
            .ToListAsync(ct);

        var created = 0;
        var day = DakarTime.ToDakar(now).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        foreach (var step in overdue)
        {
            var recipients = step.AssigneeId is not null
                ? [step.AssigneeId]
                : await RoleMembersAsync(WorkflowService.RoleOf(step.Stage), step.AuthorId, ct);
            var late = DakarTime.Relative(step.DueAt!.Value, now).Replace("il y a ", "");

            created += await NotifyOnceAsync(recipients, $"sla:{step.Id}:{day}", new NotificationService.Message(
                NotificationType.SlaOverdue, NotificationSeverity.Danger,
                $"Validation en retard : {step.Title} v{step.Number}",
                $"{Labels.Stage(step.Stage)} — échéance dépassée depuis {late}.",
                $"/documents/{step.DocumentId}/validation"), ct);

            created += await NotifyOnceAsync([step.OwnerId], $"sla-owner:{step.Id}", new NotificationService.Message(
                NotificationType.SlaOverdue, NotificationSeverity.Warning,
                $"Votre document attend : {step.Title} v{step.Number}",
                $"{Labels.Stage(step.Stage)} en retard sur le délai prévu.",
                $"/documents/{step.DocumentId}?onglet=workflow", Email: false), ct);
        }
        return created;
    }

    private async Task<int> ExpiringDocumentsAsync(DateTime now, CancellationToken ct)
    {
        var thresholds = (await settings.GetIntListAsync(SettingKeys.ExpiryAlertDays, [30, 15, 7], ct)).OrderByDescending(t => t).ToList();
        var horizon = now.AddDays(thresholds.DefaultIfEmpty(30).Max());
        var documents = await db.Documents.AsNoTracking()
            .Where(d => d.Status == DocumentStatus.Published && d.ExpiresAt != null && d.ExpiresAt < horizon)
            .Select(d => new { d.Id, d.Title, d.OwnerId, ExpiresAt = d.ExpiresAt!.Value })
            .ToListAsync(ct);
        var controllers = await RoleMembersAsync(Roles.DocumentController, null, ct);

        var created = 0;
        foreach (var d in documents)
        {
            var stamp = d.ExpiresAt.Ticks.ToString(CultureInfo.InvariantCulture);
            if (d.ExpiresAt <= now)
            {
                created += await NotifyOnceAsync([d.OwnerId, .. controllers], $"expired:{d.Id}:{stamp}", new NotificationService.Message(
                    NotificationType.ExpiryAlert, NotificationSeverity.Danger,
                    $"Document expiré : {d.Title}", "Il doit être révisé pour rester applicable.",
                    $"/documents/{d.Id}"), ct);
                continue;
            }

            var daysLeft = (d.ExpiresAt - now).TotalDays;
            // Seuil le plus serré atteint (30, puis 15, puis 7) : une alerte par seuil.
            var reached = thresholds.Where(t => daysLeft <= t).DefaultIfEmpty(-1).Min();
            if (reached < 0) continue;
            created += await NotifyOnceAsync([d.OwnerId, .. controllers], $"expiry:{d.Id}:{reached}:{stamp}", new NotificationService.Message(
                NotificationType.ExpiryAlert, NotificationSeverity.Warning,
                $"{d.Title} expire dans {Math.Ceiling(daysLeft)} jours",
                $"Échéance le {DakarTime.LongDate(d.ExpiresAt)}. Lancez la révision.",
                $"/documents/{d.Id}"), ct);
        }
        return created;
    }

    private async Task<int> NotifyOnceAsync(IEnumerable<string> userIds, string key, NotificationService.Message message, CancellationToken ct)
    {
        var ids = userIds.Distinct().ToList();
        var already = await db.Notifications.Where(n => n.DedupKey == key && ids.Contains(n.UserId)).Select(n => n.UserId).ToListAsync(ct);
        var targets = ids.Except(already).ToList();
        if (targets.Count == 0) return 0;
        await notifications.NotifyAsync(targets, message with { DedupKey = key }, ct);
        return targets.Count;
    }

    private async Task<List<string>> RoleMembersAsync(string role, string? except, CancellationToken ct) =>
        await (from ur in db.UserRoles
               join r in db.Roles on ur.RoleId equals r.Id
               join u in db.Users on ur.UserId equals u.Id
               where r.Name == role && u.IsActive && ur.UserId != except
               select ur.UserId).ToListAsync(ct);
}

/// <summary>Exécute <see cref="WorkflowAlerts"/> au démarrage puis toutes les 10 minutes.</summary>
public sealed class WorkflowAlertsJob(IServiceScopeFactory scopes, ILogger<WorkflowAlertsJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Laisse l'application finir de démarrer (migrations, seed).
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var created = await scope.ServiceProvider.GetRequiredService<WorkflowAlerts>().RunAsync(DateTime.UtcNow, stoppingToken);
                if (created > 0) logger.LogInformation("Alertes : {Count} notifications créées", created);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Alertes : erreur inattendue");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
