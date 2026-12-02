using HSSE.Data;
using HSSE.Domain;
using HSSE.Services;
using HSSE.Services.Documents;
using HSSE.Services.Files;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace HSSE.Controllers;

/// <summary>Service des fichiers stockés, avec contrôle d'accès selon ce à quoi le fichier est rattaché.</summary>
[Authorize]
public sealed class FilesController(AppDbContext db, IFileStorage storage, DocumentAccess access, CurrentUser user, AuditService audit)
    : Controller
{
    [HttpGet("/fichiers/{id:guid}")]
    public async Task<IActionResult> Get(Guid id, [FromQuery] bool telecharger, CancellationToken ct)
    {
        var file = await db.StoredFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, ct);
        if (file is null || !await CanReadAsync(file, ct)) return NotFound();

        var data = await storage.ReadAsync(file, ct);
        if (data is null) return NotFound();

        var inline = !telecharger && (file.ContentType.StartsWith("image/", StringComparison.Ordinal) || file.ContentType == "application/pdf");
        if (!file.ContentType.StartsWith("image/", StringComparison.Ordinal))
        {
            await audit.LogAsync(AuditActions.FileDownloaded, $"Téléchargement de « {file.OriginalName} »", nameof(StoredFile), file.Id,
                new { file.DocumentId }, ct);
        }

        Response.Headers.CacheControl = "private, max-age=3600";
        var disposition = new ContentDispositionHeaderValue(inline ? "inline" : "attachment");
        disposition.SetHttpFileName(file.OriginalName);
        Response.Headers.ContentDisposition = disposition.ToString();
        return File(data, file.ContentType, enableRangeProcessing: false);
    }

    private async Task<bool> CanReadAsync(StoredFile file, CancellationToken ct)
    {
        if (user.SeesEverything || file.UploadedById == user.Id) return true;
        if (file.DocumentId is { } documentId) return await access.CanViewAsync(documentId, ct);

        var evidence = await db.Evidences.AsNoTracking().Where(e => e.FileId == file.Id)
            .Select(e => new { e.DocumentId }).FirstOrDefaultAsync(ct);
        if (evidence is not null)
        {
            // Évidence non rattachée : partagée avec le personnel (communication interdépartementale).
            return evidence.DocumentId is null || await access.CanViewAsync(evidence.DocumentId.Value, ct);
        }

        var version = await db.DocumentVersions.AsNoTracking().Where(v => v.SourceFileId == file.Id)
            .Select(v => (int?)v.DocumentId).FirstOrDefaultAsync(ct);
        return version is not null && await access.CanViewAsync(version.Value, ct);
    }
}
