using System.Net;
using HSSE.Data;
using HSSE.Domain;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services;

/// <summary>
/// Notifications in-app (cloche) et e-mails (boîte d'envoi, envoyés par la tâche de fond).
/// La personne qui agit n'est jamais notifiée de sa propre action.
/// </summary>
public sealed class NotificationService(AppDbContext db, CurrentUser user, IHttpContextAccessor http, IConfiguration configuration)
{
    public sealed record Message(
        NotificationType Type,
        NotificationSeverity Severity,
        string Title,
        string? Body,
        string? Url,
        bool Email = true,
        string? DedupKey = null);

    /// <summary>Ajoute les notifications (enregistrées au prochain SaveChanges de l'appelant).</summary>
    public async Task NotifyAsync(IEnumerable<string?> userIds, Message message, CancellationToken ct = default)
    {
        var ids = userIds.Where(id => !string.IsNullOrEmpty(id) && id != user.Id).Select(id => id!).Distinct().ToList();
        if (ids.Count == 0) return;

        var recipients = await db.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id) && u.IsActive)
            .Select(u => new { u.Id, u.Email, u.FirstName, u.NotifyByEmail })
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        foreach (var recipient in recipients)
        {
            db.Notifications.Add(new Notification
            {
                UserId = recipient.Id,
                Type = message.Type,
                Severity = message.Severity,
                Title = message.Title,
                Body = message.Body,
                Url = message.Url,
                CreatedAt = now,
                DedupKey = message.DedupKey,
            });

            if (message.Email && recipient.NotifyByEmail && !string.IsNullOrEmpty(recipient.Email))
            {
                db.EmailOutbox.Add(new EmailOutbox
                {
                    To = recipient.Email,
                    Subject = $"[DocuFlow] {message.Title}",
                    HtmlBody = RenderEmail(recipient.FirstName, message),
                    TextBody = $"{message.Title}\n\n{message.Body}\n\n{AbsoluteUrl(message.Url)}",
                    CreatedAt = now,
                    DedupKey = message.DedupKey is null ? null : $"{message.DedupKey}:{recipient.Id}",
                });
            }
        }
    }

    /// <summary>Lien absolu pour les e-mails : adresse publique configurée (App:BaseUrl), sinon celle de la requête.</summary>
    private string AbsoluteUrl(string? url)
    {
        if (url is null) return string.Empty;
        // App:BaseUrl, sinon l'adresse publique fournie par Render (RENDER_EXTERNAL_URL).
        var configured = configuration["App:BaseUrl"] is { Length: > 0 } baseUrl ? baseUrl : configuration["RENDER_EXTERNAL_URL"];
        if (!string.IsNullOrWhiteSpace(configured)) return configured.TrimEnd('/') + url;
        var request = http.HttpContext?.Request;
        return request is null ? url : $"{request.Scheme}://{request.Host}{request.PathBase}{url}";
    }

    private string RenderEmail(string firstName, Message message)
    {
        var link = AbsoluteUrl(message.Url);
        Func<string?, string?> e = WebUtility.HtmlEncode;
        return $"""
            <div style="font-family:Segoe UI,Arial,sans-serif;max-width:560px;margin:0 auto;color:#1c1825">
              <div style="background:#3e3c90;color:#fff;padding:16px 24px;border-radius:12px 12px 0 0;font-weight:700">DP World DocuFlow</div>
              <div style="border:1px solid #ebebef;border-top:0;padding:24px;border-radius:0 0 12px 12px">
                <p>Bonjour {e(firstName)},</p>
                <p style="font-size:17px;font-weight:700">{e(message.Title)}</p>
                <p>{e(message.Body ?? string.Empty)}</p>
                {(string.IsNullOrEmpty(link) ? "" : $"<p><a href=\"{e(link)}\" style=\"display:inline-block;background:#3e3c90;color:#fff;padding:10px 18px;border-radius:999px;text-decoration:none;font-weight:600\">Ouvrir dans DocuFlow</a></p>")}
                <p style="color:#6e6e72;font-size:13px">Terminal à conteneurs de Dakar · HSSE. Préférences de notification : Profil › Notifications.</p>
              </div>
            </div>
            """;
    }
}
