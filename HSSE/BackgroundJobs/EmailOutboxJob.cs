using HSSE.Data;
using HSSE.Domain;
using HSSE.Services.Email;
using Microsoft.EntityFrameworkCore;

namespace HSSE.BackgroundJobs;

/// <summary>
/// Vide la boîte d'envoi toutes les 30 secondes. Un e-mail en échec est retenté (5 essais, espacés), puis marqué « Échec »
/// avec l'erreur visible dans l'administration. Rien n'est perdu si le serveur redémarre : tout est en base.
/// </summary>
public sealed class EmailOutboxJob(IServiceScopeFactory scopes, ILogger<EmailOutboxJob> logger) : BackgroundService
{
    private const int MaxAttempts = 5;
    private const int BatchSize = 25;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try
            {
                await SendPendingAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Boîte d'envoi : erreur inattendue");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task<int> SendPendingAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();

        var now = DateTime.UtcNow;
        var pending = await db.EmailOutbox
            .Where(e => e.Status == EmailStatus.Pending)
            .OrderBy(e => e.CreatedAt)
            .Take(BatchSize)
            .ToListAsync(ct);

        var sent = 0;
        foreach (var email in pending)
        {
            // Espacement des nouvelles tentatives : 1, 4, 9, 16 minutes.
            if (email.Attempts > 0 && email.CreatedAt.AddMinutes(email.Attempts * email.Attempts) > now) continue;

            email.Attempts++;
            try
            {
                await sender.SendAsync(new OutgoingEmail(email.To, email.Subject, email.HtmlBody, email.TextBody), ct);
                email.Status = EmailStatus.Sent;
                email.SentAt = DateTime.UtcNow;
                email.LastError = null;
                sent++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                email.LastError = e.Message.Length > 2000 ? e.Message[..2000] : e.Message;
                if (email.Attempts >= MaxAttempts) email.Status = EmailStatus.Failed;
                logger.LogWarning("E-mail {Id} vers {To} : échec {Attempts}/{Max} — {Error}", email.Id, email.To, email.Attempts, MaxAttempts, e.Message);
            }
            await db.SaveChangesAsync(ct);
        }
        return sent;
    }
}
