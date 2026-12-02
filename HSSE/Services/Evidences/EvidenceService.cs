using System.Globalization;
using HSSE.Data;
using HSSE.Domain;
using HSSE.Services.Documents;
using HSSE.Services.Files;
using HSSE.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services.Evidences;

/// <summary>Champs envoyés par le formulaire (en direct ou depuis la file hors ligne du navigateur).</summary>
public sealed class EvidenceUpload
{
    /// <summary>Identifiant généré par le navigateur : un renvoi après coupure ne crée jamais de doublon.</summary>
    public Guid ClientId { get; set; }

    public EvidenceType Type { get; set; } = EvidenceType.Photo;
    public string? Title { get; set; }
    public string? Description { get; set; }
    public int? DocumentId { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public double? Accuracy { get; set; }

    /// <summary>Moment de la prise de vue côté appareil (ISO 8601), sinon l'heure de réception.</summary>
    public DateTime? CapturedAt { get; set; }

    public IFormFile? File { get; set; }
}

public sealed class EvidenceFilter
{
    public string? Type { get; set; }
    public string? Dept { get; set; }
    public int? Document { get; set; }
    public string? Du { get; set; }
    public string? Au { get; set; }
    public bool Miennes { get; set; }
    public int Page { get; set; } = 1;
}

public sealed record EvidenceCard(int Id, EvidenceType Type, string Title, string? Description, Guid FileId, string ContentType,
    string FileName, long Size, double? Latitude, double? Longitude, double? Accuracy, DateTime CapturedAt, DateTime CreatedAt,
    string AuthorId, string AuthorName, string? Department, int? DocumentId, string? DocumentTitle, string? DocumentCode)
{
    public bool IsImage => ContentType.StartsWith("image/", StringComparison.Ordinal);
    public bool HasLocation => Latitude is not null && Longitude is not null;
    public string LatText => Latitude?.ToString("0.00000", CultureInfo.InvariantCulture) ?? "";
    public string LonText => Longitude?.ToString("0.00000", CultureInfo.InvariantCulture) ?? "";
}

/// <summary>
/// Évidences terrain : photos géolocalisées, rapports d'intervention, comptes-rendus, justificatifs.
/// Rattachées à un document, elles suivent ses droits de lecture ; sans document, elles sont partagées avec le personnel.
/// </summary>
public sealed class EvidenceService(
    AppDbContext db,
    CurrentUser user,
    DocumentAccess access,
    IFileStorage files,
    NotificationService notifications,
    AuditService audit)
{
    public const int PageSize = 24;

    public sealed record CreateResult(int Id, bool Duplicate);

    public async Task<OperationResult<CreateResult>> CreateAsync(EvidenceUpload upload, CancellationToken ct = default)
    {
        if (upload.ClientId == Guid.Empty) upload.ClientId = Guid.NewGuid();

        // Renvoi d'une évidence déjà reçue (file hors ligne rejouée) : on confirme sans dupliquer.
        var existing = await db.Evidences.IgnoreQueryFilters()
            .Where(e => e.ClientId == upload.ClientId).Select(e => new { e.Id, e.AuthorId }).FirstOrDefaultAsync(ct);
        if (existing is not null)
        {
            return existing.AuthorId == user.Id
                ? OperationResult<CreateResult>.Success(new CreateResult(existing.Id, true))
                : OperationResult<CreateResult>.Fail("Identifiant d'évidence déjà utilisé.");
        }

        var title = upload.Title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length < 3) return OperationResult<CreateResult>.Fail("Donnez un titre (3 caractères au moins).");
        if (title.Length > 200) return OperationResult<CreateResult>.Fail("Titre trop long (200 caractères maximum).");
        if (upload.Description is { Length: > 2000 }) return OperationResult<CreateResult>.Fail("Description trop longue (2 000 caractères maximum).");
        if (!Enum.IsDefined(upload.Type)) return OperationResult<CreateResult>.Fail("Type d'évidence inconnu.");

        var kinds = upload.Type == EvidenceType.Photo ? FileKinds.Images : FileKinds.Evidence;
        var file = await FileValidator.ReadAsync(upload.File, kinds, ct);
        if (!file.Ok) return OperationResult<CreateResult>.Fail(file.Error!);

        Document? document = null;
        if (upload.DocumentId is { } documentId)
        {
            if (!await access.CanViewAsync(documentId, ct)) return OperationResult<CreateResult>.Fail("Document introuvable.");
            document = await db.Documents.AsNoTracking().FirstAsync(d => d.Id == documentId, ct);
        }

        if (upload.Latitude is { } lat && (lat < -90 || lat > 90)) upload.Latitude = null;
        if (upload.Longitude is { } lon && (lon < -180 || lon > 180)) upload.Longitude = null;
        if (upload.Latitude is null || upload.Longitude is null) upload.Latitude = upload.Longitude = upload.Accuracy = null;

        var now = DateTime.UtcNow;
        // Heure de l'appareil acceptée si plausible (pas dans le futur, moins de 30 jours : file hors ligne).
        var captured = upload.CapturedAt is { } at && at.ToUniversalTime() <= now.AddMinutes(5) && at.ToUniversalTime() > now.AddDays(-30)
            ? at.ToUniversalTime() : now;

        var stored = await files.SaveAsync(file.Data!, upload.File!.FileName, file.ContentType!, user.Id, ct);
        var evidence = new Evidence
        {
            ClientId = upload.ClientId,
            DocumentId = document?.Id,
            Type = upload.Type,
            Title = title,
            Description = string.IsNullOrWhiteSpace(upload.Description) ? null : upload.Description.Trim(),
            FileId = stored.Id,
            Latitude = upload.Latitude,
            Longitude = upload.Longitude,
            Accuracy = upload.Accuracy is { } acc ? Math.Round(Math.Clamp(acc, 0, 100_000), 1) : null,
            CapturedAt = captured,
            AuthorId = user.Id,
            DepartmentId = user.DepartmentId,
        };
        db.Evidences.Add(evidence);

        if (document is not null)
        {
            await notifications.NotifyAsync([document.OwnerId], new NotificationService.Message(
                NotificationType.System, NotificationSeverity.Info,
                $"Nouvelle évidence : {document.Title}",
                $"{user.Name} a ajouté « {title} » ({Labels.Evidence(upload.Type).ToLowerInvariant()}).",
                $"/documents/{document.Id}?onglet=evidences", Email: false), ct);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Deux envois simultanés du même élément (onglet + synchronisation) : le premier a gagné.
            db.ChangeTracker.Clear();
            var winner = await db.Evidences.IgnoreQueryFilters().Where(e => e.ClientId == upload.ClientId)
                .Select(e => (int?)e.Id).FirstOrDefaultAsync(ct);
            if (winner is null) throw;
            return OperationResult<CreateResult>.Success(new CreateResult(winner.Value, true));
        }

        await audit.LogAsync(AuditActions.EvidenceAdded, $"Évidence « {title} »{(document is null ? "" : $" sur « {document.Title} »")}",
            document is null ? nameof(Evidence) : nameof(Document), document?.Id ?? evidence.Id,
            new { evidence = evidence.Id, type = upload.Type.ToString(), gps = evidence.Latitude is not null }, ct);
        return OperationResult<CreateResult>.Success(new CreateResult(evidence.Id, false));
    }

    /// <summary>Évidences visibles : sans document, ou rattachées à un document que l'utilisateur peut consulter.</summary>
    private async Task<IQueryable<Evidence>> VisibleAsync(CancellationToken ct)
    {
        var query = db.Evidences.AsNoTracking();
        if (user.SeesEverything) return query;
        var documents = (await access.VisibleAsync(db.Documents, ct)).Select(d => d.Id);
        return query.Where(e => e.DocumentId == null || documents.Contains(e.DocumentId.Value) || e.AuthorId == user.Id);
    }

    public async Task<(IReadOnlyList<EvidenceCard> Items, PageInfo Paging, IReadOnlyDictionary<EvidenceType, int> Counts)> SearchAsync(
        EvidenceFilter filter, CancellationToken ct = default)
    {
        var query = await VisibleAsync(ct);
        if (!string.IsNullOrEmpty(filter.Dept)) query = query.Where(e => e.Department!.Code == filter.Dept);
        if (filter.Document is { } doc) query = query.Where(e => e.DocumentId == doc);
        if (filter.Miennes) query = query.Where(e => e.AuthorId == user.Id);
        if (DateOnly.TryParse(filter.Du, CultureInfo.InvariantCulture, out var from))
        {
            var start = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            query = query.Where(e => e.CapturedAt >= start);
        }
        if (DateOnly.TryParse(filter.Au, CultureInfo.InvariantCulture, out var to))
        {
            var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            query = query.Where(e => e.CapturedAt < end);
        }

        var counts = await query.GroupBy(e => e.Type).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        if (Enum.TryParse<EvidenceType>(filter.Type, out var type)) query = query.Where(e => e.Type == type);

        var total = await query.CountAsync(ct);
        var page = Math.Clamp(filter.Page, 1, Math.Max(1, (int)Math.Ceiling(total / (double)PageSize)));
        filter.Page = page;
        var items = await Project(query.OrderByDescending(e => e.CapturedAt).ThenByDescending(e => e.Id)
            .Skip((page - 1) * PageSize).Take(PageSize)).ToListAsync(ct);
        return (items, new PageInfo(page, PageSize, total), counts);
    }

    public async Task<EvidenceCard?> GetAsync(int id, CancellationToken ct = default) =>
        await Project((await VisibleAsync(ct)).Where(e => e.Id == id)).FirstOrDefaultAsync(ct);

    public async Task<OperationResult<bool>> DeleteAsync(int id, CancellationToken ct = default)
    {
        var evidence = await db.Evidences.FirstOrDefaultAsync(e => e.Id == id, ct);
        if (evidence is null) return OperationResult<bool>.Fail("Évidence introuvable.");
        if (!CanDelete(evidence.AuthorId)) return OperationResult<bool>.Denied();
        db.Evidences.Remove(evidence); // suppression logique : la preuve reste en base pour l'audit
        audit.Add(AuditActions.EvidenceRemoved, $"Évidence retirée : « {evidence.Title} »", nameof(Evidence), evidence.Id);
        await db.SaveChangesAsync(ct);
        return OperationResult<bool>.Success(true);
    }

    public bool CanDelete(string authorId) =>
        authorId == user.Id || user.Is(Roles.DocumentController) || user.Is(Roles.SuperAdmin);

    private static IQueryable<EvidenceCard> Project(IQueryable<Evidence> query) =>
        query.Select(e => new EvidenceCard(e.Id, e.Type, e.Title, e.Description, e.FileId, e.File!.ContentType, e.File.OriginalName,
            e.File.Size, e.Latitude, e.Longitude, e.Accuracy, e.CapturedAt, e.CreatedAt, e.AuthorId,
            e.Author!.FirstName + " " + e.Author.LastName, e.Department != null ? e.Department.Name : null,
            e.DocumentId, e.Document != null ? e.Document.Title : null, e.Document != null ? e.Document.Code : null));
}
