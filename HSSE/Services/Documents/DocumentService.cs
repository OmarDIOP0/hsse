using System.Globalization;
using System.Text.RegularExpressions;
using HSSE.Data;
using HSSE.Domain;
using HSSE.Services.Files;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services.Documents;

/// <summary>Résultat d'une opération métier : succès ou message d'erreur affichable.</summary>
public sealed record OperationResult<T>(T? Value, string? Error, bool Conflict = false, bool Forbidden = false)
{
    public bool Ok => Error is null;
    public static OperationResult<T> Success(T value) => new(value, null);
    public static OperationResult<T> Fail(string error) => new(default, error);
    public static OperationResult<T> Denied(string error = "Action non autorisée.") => new(default, error, Forbidden: true);
}

/// <summary>Création, rédaction, révision, métadonnées, commentaires et images des documents.</summary>
public sealed partial class DocumentService(
    AppDbContext db,
    CurrentUser user,
    DocumentAccess access,
    CodificationService codification,
    ContentSanitizer sanitizer,
    IFileStorage files,
    AuditService audit,
    NotificationService notifications,
    UserManager<ApplicationUser> users)
{
    public async Task<OperationResult<Document>> CreateAsync(DocumentForm form, CancellationToken ct = default)
    {
        if (!user.CanAuthor) return OperationResult<Document>.Denied("Seuls les rédacteurs peuvent créer un document.");

        var template = await db.DocumentTemplates.Include(t => t.Sections).Include(t => t.DocumentType)
            .FirstOrDefaultAsync(t => t.Id == form.TemplateId && t.IsActive, ct);
        if (template is null) return OperationResult<Document>.Fail("Modèle introuvable ou désactivé.");
        if (!await db.Departments.AnyAsync(d => d.Id == form.DepartmentId, ct))
            return OperationResult<Document>.Fail("Département introuvable.");

        var check = await ValidatePeopleAsync(form.ApproverId, form.HsseReviewerId);
        if (check is not null) return OperationResult<Document>.Fail(check);

        StoredFile? source = null;
        FileValidator.Result? upload = null;
        if (form.Mode == "import")
        {
            upload = await FileValidator.ReadAsync(form.SourceFile, FileKinds.Documents, ct);
            if (!upload.Ok) return OperationResult<Document>.Fail(upload.Error!);
        }

        var code = await codification.NextCodeAsync(form.DepartmentId, template.DocumentTypeId, ct);
        var document = new Document
        {
            Code = code,
            Title = form.Title.Trim(),
            DocumentTypeId = template.DocumentTypeId,
            DepartmentId = form.DepartmentId,
            TemplateId = template.Id,
            Classification = form.Classification,
            OwnerId = user.Id,
            ApproverId = NullIfEmpty(form.ApproverId),
            HsseReviewerId = NullIfEmpty(form.HsseReviewerId),
            ValidityMonths = form.ValidityMonths,
            Keywords = NormalizeKeywords(form.Keywords),
            Status = DocumentStatus.Draft,
        };
        ApplyAudience(document, form);
        await ApplyLinksAsync(document, form.LinkedDocumentIds, ct);

        var version = new DocumentVersion { Number = 1, AuthorId = user.Id, Status = DocumentStatus.Draft };
        foreach (var section in template.Sections.OrderBy(s => s.SortOrder))
        {
            version.Sections.Add(new DocumentVersionSection
            {
                Key = section.Key, Title = section.Title, SortOrder = section.SortOrder,
                Html = form.Mode == "import" ? string.Empty : sanitizer.Clean(section.DefaultHtml),
            });
        }
        document.Versions.Add(version);
        db.Documents.Add(document);

        if (upload is not null)
        {
            source = await files.SaveAsync(upload.Data!, form.SourceFile!.FileName, upload.ContentType!, user.Id, ct);
            version.SourceFileId = source.Id;
        }

        await db.SaveChangesAsync(ct);
        if (source is not null) source.DocumentId = document.Id;
        audit.Add(AuditActions.DocumentCreated, $"Création de « {document.Title} » ({document.Code})", nameof(Document), document.Id,
            new { template = template.Name, mode = form.Mode });
        await db.SaveChangesAsync(ct);
        return OperationResult<Document>.Success(document);
    }

    public async Task<OperationResult<Document>> UpdateMetadataAsync(int documentId, DocumentForm form, CancellationToken ct = default)
    {
        var document = await db.Documents.Include(d => d.Audiences).Include(d => d.Links).Include(d => d.Versions)
            .FirstOrDefaultAsync(d => d.Id == documentId, ct);
        if (document is null) return OperationResult<Document>.Fail("Document introuvable.");

        var working = document.Versions.Where(v => DocumentAccess.IsWorking(v.Status)).MaxBy(v => v.Number);
        var controller = user.Is(Roles.DocumentController) || user.Is(Roles.SuperAdmin);
        if (!controller && !access.CanEdit(document, working)) return OperationResult<Document>.Denied();

        var check = await ValidatePeopleAsync(form.ApproverId, form.HsseReviewerId);
        if (check is not null) return OperationResult<Document>.Fail(check);

        document.Title = form.Title.Trim();
        document.Classification = form.Classification;
        document.ValidityMonths = form.ValidityMonths;
        document.Keywords = NormalizeKeywords(form.Keywords);
        document.ApproverId = NullIfEmpty(form.ApproverId);
        document.HsseReviewerId = NullIfEmpty(form.HsseReviewerId);
        // Le département fixe la codification : il ne change pas après création.
        document.Audiences.Clear();
        ApplyAudience(document, form);
        document.Links.Clear();
        await ApplyLinksAsync(document, form.LinkedDocumentIds.Where(id => id != document.Id), ct);

        audit.Add(AuditActions.DocumentUpdated, $"Métadonnées modifiées : « {document.Title} »", nameof(Document), document.Id);
        await db.SaveChangesAsync(ct);
        return OperationResult<Document>.Success(document);
    }

    /// <summary>Autosauvegarde de la version de travail (contrôle de concurrence par jeton).</summary>
    public async Task<OperationResult<(Guid RowVersion, DateTime SavedAt)>> SaveDraftAsync(int documentId, SaveDraftRequest request,
        CancellationToken ct = default)
    {
        var document = await db.Documents.FirstOrDefaultAsync(d => d.Id == documentId, ct);
        var version = await db.DocumentVersions.Include(v => v.Sections)
            .FirstOrDefaultAsync(v => v.Id == request.VersionId && v.DocumentId == documentId, ct);
        if (document is null || version is null) return OperationResult<(Guid, DateTime)>.Fail("Document introuvable.");
        document.Versions.Add(version);
        if (!access.CanEdit(document, version))
            return OperationResult<(Guid, DateTime)>.Denied("Ce document n'est plus modifiable (il a peut-être été soumis).");
        if (document.RowVersion != request.RowVersion)
            return new(default, "Le document a été modifié ailleurs. Rechargez la page pour récupérer la dernière version.", Conflict: true);

        foreach (var section in version.Sections)
        {
            if (request.Sections.TryGetValue(section.Key, out var html))
            {
                section.Html = sanitizer.Clean(html);
            }
        }
        if (request.ChangeSummary is not null)
        {
            version.ChangeSummary = request.ChangeSummary.Trim()[..Math.Min(2000, request.ChangeSummary.Trim().Length)];
        }
        version.UpdatedAt = DateTime.UtcNow;
        db.Entry(document).State = EntityState.Modified; // nouveau jeton de concurrence + date de modification

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new(default, "Le document a été modifié ailleurs. Rechargez la page.", Conflict: true);
        }
        return OperationResult<(Guid, DateTime)>.Success((document.RowVersion, version.UpdatedAt.Value));
    }

    /// <summary>Nouvelle révision : copie de la version publiée (ou de la dernière version rejetée).</summary>
    public async Task<OperationResult<DocumentVersion>> CreateRevisionAsync(int documentId, CancellationToken ct = default)
    {
        var document = await db.Documents.Include(d => d.Versions).ThenInclude(v => v.Sections)
            .FirstOrDefaultAsync(d => d.Id == documentId, ct);
        if (document is null) return OperationResult<DocumentVersion>.Fail("Document introuvable.");

        var working = document.Versions.Where(v => DocumentAccess.IsWorking(v.Status)).MaxBy(v => v.Number);
        var latest = document.Versions.MaxBy(v => v.Number);
        if (!access.CanRevise(document, working, latest)) return OperationResult<DocumentVersion>.Denied();

        var source = document.Versions.FirstOrDefault(v => v.Id == document.CurrentVersionId) ?? latest!;
        var revision = new DocumentVersion
        {
            Number = latest!.Number + 1,
            AuthorId = user.Id,
            Status = DocumentStatus.Draft,
            SourceFileId = source.SourceFileId,
        };
        foreach (var section in source.Sections.OrderBy(s => s.SortOrder))
        {
            revision.Sections.Add(new DocumentVersionSection
            {
                Key = section.Key, Title = section.Title, Html = section.Html, SortOrder = section.SortOrder,
            });
        }
        document.Versions.Add(revision);
        document.Status = DocumentStatus.Draft;
        audit.Add(AuditActions.VersionCreated, $"Nouvelle révision v{revision.Number} de « {document.Title} »",
            nameof(Document), document.Id);
        await db.SaveChangesAsync(ct);
        return OperationResult<DocumentVersion>.Success(revision);
    }

    public async Task<OperationResult<StoredFile>> UploadImageAsync(int documentId, IFormFile? file, CancellationToken ct = default)
    {
        var document = await db.Documents.Include(d => d.Versions).FirstOrDefaultAsync(d => d.Id == documentId, ct);
        if (document is null) return OperationResult<StoredFile>.Fail("Document introuvable.");
        var working = document.Versions.Where(v => DocumentAccess.IsWorking(v.Status)).MaxBy(v => v.Number);
        if (!access.CanEdit(document, working)) return OperationResult<StoredFile>.Denied();

        var upload = await FileValidator.ReadAsync(file, FileKinds.Images, ct);
        if (!upload.Ok) return OperationResult<StoredFile>.Fail(upload.Error!);

        var stored = await files.SaveAsync(upload.Data!, file!.FileName, upload.ContentType!, user.Id, ct);
        stored.DocumentId = document.Id;
        await db.SaveChangesAsync(ct);
        return OperationResult<StoredFile>.Success(stored);
    }

    /// <summary>Commentaire du fil de communication, avec mentions @Prénom Nom notifiées.</summary>
    public async Task<OperationResult<ReviewComment>> AddCommentAsync(int documentId, string? body, string? sectionKey,
        CancellationToken ct = default)
    {
        var text = (body ?? string.Empty).Trim();
        if (text.Length < 2) return OperationResult<ReviewComment>.Fail("Le commentaire est vide.");
        if (text.Length > 4000) return OperationResult<ReviewComment>.Fail("Commentaire trop long (4 000 caractères maximum).");
        if (!await access.CanViewAsync(documentId, ct)) return OperationResult<ReviewComment>.Denied();

        var document = await db.Documents.AsNoTracking().FirstAsync(d => d.Id == documentId, ct);
        var comment = new ReviewComment
        {
            DocumentId = documentId,
            Kind = CommentKind.Discussion,
            SectionKey = string.IsNullOrWhiteSpace(sectionKey) ? null : sectionKey,
            AuthorId = user.Id,
            Body = text,
        };
        db.ReviewComments.Add(comment);

        var mentioned = await MentionedUserIdsAsync(text, ct);
        await notifications.NotifyAsync(mentioned, new NotificationService.Message(
            NotificationType.Mention, NotificationSeverity.Info, $"{user.Name} vous a mentionné",
            $"« {Shorten(text, 140)} » — {document.Title}", $"/documents/{documentId}?onglet=commentaires"), ct);

        await db.SaveChangesAsync(ct);
        return OperationResult<ReviewComment>.Success(comment);
    }

    public async Task<string> PreviewCodeAsync(int departmentId, int templateId, CancellationToken ct = default)
    {
        var department = await db.Departments.AsNoTracking().FirstOrDefaultAsync(d => d.Id == departmentId, ct);
        var type = await db.DocumentTemplates.AsNoTracking().Where(t => t.Id == templateId).Select(t => t.DocumentType).FirstOrDefaultAsync(ct);
        if (department is null || type is null) return "DPW-DKR-…";
        var last = await db.CodeSequences.Where(s => s.DepartmentId == departmentId && s.DocumentTypeId == type.Id)
            .Select(s => (int?)s.LastNumber).FirstOrDefaultAsync(ct) ?? 0;
        return CodificationService.Format("DPW-DKR", department.Code, type.Code, last + 1);
    }

    // ------------------------------------------------------------------ Aides

    private async Task<string?> ValidatePeopleAsync(string? approverId, string? hsseId)
    {
        if (!string.IsNullOrEmpty(approverId))
        {
            var approver = await users.FindByIdAsync(approverId);
            if (approver is null || !await users.IsInRoleAsync(approver, Roles.Approver))
                return "L'approbateur choisi n'a pas le rôle Approbateur.";
        }
        if (!string.IsNullOrEmpty(hsseId))
        {
            var reviewer = await users.FindByIdAsync(hsseId);
            if (reviewer is null || !await users.IsInRoleAsync(reviewer, Roles.HsseReviewer))
                return "Le réviseur choisi n'a pas le rôle Réviseur HSSE.";
        }
        return null;
    }

    private static void ApplyAudience(Document document, DocumentForm form)
    {
        foreach (var id in form.AudienceDepartmentIds.Distinct())
            document.Audiences.Add(new DocumentAudience { Type = AudienceType.Department, DepartmentId = id });
        foreach (var id in form.AudienceFunctionIds.Distinct())
            document.Audiences.Add(new DocumentAudience { Type = AudienceType.JobFunction, JobFunctionId = id });
        foreach (var id in form.AudienceListIds.Distinct())
            document.Audiences.Add(new DocumentAudience { Type = AudienceType.DistributionList, DistributionListId = id });
    }

    private async Task ApplyLinksAsync(Document document, IEnumerable<int> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToList();
        var existing = await db.Documents.Where(d => wanted.Contains(d.Id)).Select(d => d.Id).ToListAsync(ct);
        foreach (var id in existing) document.Links.Add(new DocumentLink { LinkedDocumentId = id });
    }

    private async Task<List<string>> MentionedUserIdsAsync(string text, CancellationToken ct)
    {
        if (!text.Contains('@')) return [];
        var people = await db.Users.AsNoTracking().Where(u => u.IsActive)
            .Select(u => new { u.Id, Name = u.FirstName + " " + u.LastName }).ToListAsync(ct);
        return people.Where(p => text.Contains("@" + p.Name, StringComparison.OrdinalIgnoreCase)).Select(p => p.Id).ToList();
    }

    private static string NormalizeKeywords(string? keywords) =>
        string.Join(", ", (keywords ?? string.Empty)
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(k => Spaces().Replace(k, " ").ToLower(CultureInfo.GetCultureInfo("fr-FR")))
            .Distinct()
            .Take(20));

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..max].TrimEnd() + "…";

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
