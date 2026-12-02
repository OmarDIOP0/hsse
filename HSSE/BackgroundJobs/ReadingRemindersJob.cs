using HSSE.Data;
using HSSE.Domain;
using HSSE.Infrastructure;
using HSSE.Services;
using Microsoft.EntityFrameworkCore;

namespace HSSE.BackgroundJobs;

/// <summary>
/// Rappels de lecture calculés à partir des dates (rattrapés si le serveur a dormi, jamais envoyés deux fois) :
/// <list type="bullet">
/// <item>avant l'échéance : J-3 puis J-1 (paramètre Reminders.DaysBefore) ;</item>
/// <item>après : J+1 (Reminders.DaysAfter), puis chaque semaine (Reminders.WeeklyAfterDue) ;</item>
/// <item>escalade au supérieur hiérarchique une fois l'échéance dépassée d'un jour.</item>
/// </list>
/// Les campagnes entièrement signées sont clôturées.
/// </summary>
public sealed class ReadingReminders(AppDbContext db, NotificationService notifications, ISettingsService settings)
{
    public async Task<int> RunAsync(DateTime now, CancellationToken ct = default)
    {
        var before = (await settings.GetIntListAsync(SettingKeys.ReminderDaysBefore, [3, 1], ct)).OrderBy(d => d).ToList();
        var after = await settings.GetIntAsync(SettingKeys.ReminderDaysAfter, 1, ct);
        var weekly = Math.Max(1, await settings.GetIntAsync(SettingKeys.ReminderWeeklyAfterDue, 7, ct));

        var pending = await db.ReadSignatures
            .Include(s => s.Campaign).ThenInclude(c => c!.Document)
            .Include(s => s.Campaign).ThenInclude(c => c!.Version)
            .Include(s => s.User)
            .Where(s => s.Status == SignatureStatus.Pending && s.Campaign!.Status == CampaignStatus.Active
                        && s.Campaign.Document!.Status != DocumentStatus.Archived)
            .ToListAsync(ct);

        var sent = 0;
        foreach (var signature in pending)
        {
            var campaign = signature.Campaign!;
            var document = campaign.Document!;
            var daysLeft = (campaign.DueAt - now).TotalDays;
            string? kind = null;

            if (daysLeft > 0)
            {
                // Seuil le plus serré atteint (J-1 plutôt que J-3) ; rien dans les 12 h qui suivent la demande initiale.
                var threshold = before.Where(d => daysLeft <= d).DefaultIfEmpty(-1).Min();
                if (threshold > 0 && now - campaign.LaunchedAt > TimeSpan.FromHours(12)) kind = $"J-{threshold}";
            }
            else
            {
                var overdue = -daysLeft;
                if (overdue >= after)
                {
                    var week = (int)Math.Floor((overdue - after) / weekly);
                    kind = week == 0 ? $"J+{after}" : $"S{week}";
                }
            }
            if (kind is null) continue;

            var key = $"sign-reminder:{signature.Id}:{kind}";
            if (await db.Notifications.AnyAsync(n => n.DedupKey == key && n.UserId == signature.UserId, ct)) continue;

            var late = daysLeft <= 0;
            await notifications.NotifyAsync([signature.UserId], new NotificationService.Message(
                NotificationType.SignatureReminder, late ? NotificationSeverity.Danger : NotificationSeverity.Warning,
                late ? $"En retard : {document.Title} à lire et signer" : $"Rappel : {document.Title} à lire et signer",
                late ? $"L'échéance du {DakarTime.LongDate(campaign.DueAt)} est dépassée."
                     : $"Il vous reste {Math.Ceiling(daysLeft)} jour{(Math.Ceiling(daysLeft) > 1 ? "s" : "")} (échéance le {DakarTime.LongDate(campaign.DueAt)}).",
                $"/documents/{document.Id}/lire", DedupKey: key), ct);
            signature.ReminderCount++;
            signature.LastReminderAt = now;
            sent++;

            // Escalade au manager, une seule fois, dès le premier rappel de retard.
            if (late && signature.EscalatedAt is null && signature.User?.ManagerId is { } managerId)
            {
                await notifications.NotifyAsync([managerId], new NotificationService.Message(
                    NotificationType.SignatureReminder, NotificationSeverity.Warning,
                    $"{signature.User.FullName} n'a pas signé : {document.Title}",
                    $"Échéance dépassée depuis le {DakarTime.LongDate(campaign.DueAt)}.",
                    $"/documents/{document.Id}?onglet=signatures", DedupKey: $"sign-escalation:{signature.Id}"), ct);
                signature.EscalatedAt = now;
                sent++;
            }
        }

        // Campagnes terminées (tout le monde a signé).
        var complete = await db.ReadingCampaigns
            .Where(c => c.Status == CampaignStatus.Active && c.Signatures.Count > 0 && c.Signatures.All(s => s.Status == SignatureStatus.Signed))
            .ToListAsync(ct);
        foreach (var campaign in complete)
        {
            campaign.Status = CampaignStatus.Closed;
            campaign.ClosedAt = now;
        }

        await db.SaveChangesAsync(ct);
        return sent;
    }
}

/// <summary>Exécute <see cref="ReadingReminders"/> au démarrage puis toutes les 15 minutes.</summary>
public sealed class ReadingRemindersJob(IServiceScopeFactory scopes, ILogger<ReadingRemindersJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var sent = await scope.ServiceProvider.GetRequiredService<ReadingReminders>().RunAsync(DateTime.UtcNow, stoppingToken);
                if (sent > 0) logger.LogInformation("Rappels de lecture : {Count} envoyés", sent);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Rappels de lecture : erreur inattendue");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
