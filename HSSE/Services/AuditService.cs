using System.Text.Json;
using HSSE.Data;
using HSSE.Domain;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services;

/// <summary>Écrit dans le journal d'audit (immuable) avec l'utilisateur, l'IP et l'appareil de la requête.</summary>
public sealed class AuditService(AppDbContext db, CurrentUser user, IHttpContextAccessor http)
{
    /// <summary>Ajoute une entrée ; enregistrée au prochain SaveChanges (même transaction que l'action).</summary>
    public void Add(string action, string summary, string? entityType = null, object? entityId = null, object? data = null)
    {
        var context = http.HttpContext;
        db.AuditLogs.Add(new AuditLog
        {
            OccurredAt = DateTime.UtcNow,
            UserId = user.IsAuthenticated ? user.Id : null,
            UserName = user.IsAuthenticated ? user.Name : null,
            Action = action,
            EntityType = entityType,
            EntityId = entityId?.ToString(),
            Summary = summary.Length > 1000 ? summary[..1000] : summary,
            IpAddress = context?.Connection.RemoteIpAddress?.ToString(),
            UserAgent = Truncate(context?.Request.Headers.UserAgent.ToString(), 400),
            Data = data is null ? null : JsonSerializer.Serialize(data),
        });
    }

    public async Task LogAsync(string action, string summary, string? entityType = null, object? entityId = null,
        object? data = null, CancellationToken ct = default)
    {
        Add(action, summary, entityType, entityId, data);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Consultation d'un document : une entrée par personne et par document toutes les 10 minutes.</summary>
    public async Task LogViewAsync(Document document, int versionNumber, CancellationToken ct = default)
    {
        var since = DateTime.UtcNow.AddMinutes(-10);
        var id = document.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var recent = await db.AuditLogs.AnyAsync(a => a.UserId == user.Id && a.Action == AuditActions.DocumentViewed
                                                       && a.EntityId == id && a.OccurredAt > since, ct);
        if (recent) return;
        await LogAsync(AuditActions.DocumentViewed, $"Consultation de « {document.Title} » v{versionNumber}",
            nameof(Document), document.Id, ct: ct);
    }

    private static string? Truncate(string? value, int max) =>
        string.IsNullOrEmpty(value) ? null : value.Length > max ? value[..max] : value;
}
