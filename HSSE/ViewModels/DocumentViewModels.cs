using System.ComponentModel.DataAnnotations;
using HSSE.Domain;
using HSSE.Services.Documents;

namespace HSSE.ViewModels;

/// <summary>Pagination côté serveur.</summary>
public sealed record PageInfo(int Page, int PageSize, int Total)
{
    public int Pages => Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));
    public int From => Total == 0 ? 0 : (Page - 1) * PageSize + 1;
    public int To => Math.Min(Total, Page * PageSize);
    public bool HasPrevious => Page > 1;
    public bool HasNext => Page < Pages;

    /// <summary>Pages à afficher (avec trous « … » représentés par 0).</summary>
    public IEnumerable<int> Window()
    {
        var pages = new SortedSet<int> { 1, Pages };
        for (var p = Page - 1; p <= Page + 1; p++) if (p >= 1 && p <= Pages) pages.Add(p);
        var previous = 0;
        foreach (var p in pages)
        {
            if (previous != 0 && p - previous > 1) yield return 0;
            yield return p;
            previous = p;
        }
    }
}

/// <summary>Barre de pagination : liens classiques (sans JS) enrichis par htmx si une cible est donnée.</summary>
public sealed record PagerModel(PageInfo Paging, Func<int, string> UrlFor, string? HxTarget = null, string Noun = "éléments");

public sealed class LibraryQuery
{
    public string? Q { get; set; }
    public string? Type { get; set; }
    public string? Dept { get; set; }
    public string? Statut { get; set; }
    public string? Classif { get; set; }
    public string Tri { get; set; } = "recent";
    public string Vue { get; set; } = "liste";
    public int Page { get; set; } = 1;

    public Dictionary<string, string?> RouteValues(int? page = null, string? statut = null, bool keepStatus = true) => new()
    {
        ["q"] = Q, ["type"] = Type, ["dept"] = Dept, ["statut"] = keepStatus ? statut ?? Statut : statut,
        ["classif"] = Classif, ["tri"] = Tri == "recent" ? null : Tri, ["vue"] = Vue == "liste" ? null : Vue,
        ["page"] = page is null or 1 ? null : page.ToString(),
    };

    public bool HasFilters => !string.IsNullOrWhiteSpace(Q) || Type is not null || Dept is not null || Classif is not null
                              || (Statut is not null && Statut != "tous");
}

public sealed record DocumentListItem(
    int Id,
    string Code,
    string Title,
    string TypeCode,
    string TypeName,
    string TypeIcon,
    string DepartmentName,
    string DepartmentTone,
    Classification Classification,
    DocumentStatus Status,
    int? CurrentVersionNumber,
    int LatestVersionNumber,
    DocumentStatus LatestVersionStatus,
    DateTime UpdatedAt,
    DateTime? ExpiresAt,
    string OwnerName)
{
    public bool IsPublished => CurrentVersionNumber is not null && Status != DocumentStatus.Archived;

    /// <summary>Révision en cours au-dessus d'une version publiée.</summary>
    public bool HasRevisionInProgress => IsPublished && LatestVersionNumber > CurrentVersionNumber
                                         && DocumentAccess.IsWorking(LatestVersionStatus);

    public bool IsExpired(DateTime now) => IsPublished && ExpiresAt < now;
    public bool ExpiresSoon(DateTime now) => IsPublished && ExpiresAt >= now && ExpiresAt < now.AddDays(30);
}

public sealed record FilterChip(string Key, string Label, int Count);
public sealed record FilterOption(string Value, string Label);

public sealed class LibraryViewModel
{
    public required LibraryQuery Query { get; init; }
    public required IReadOnlyList<DocumentListItem> Items { get; init; }
    public required PageInfo Paging { get; init; }
    public required IReadOnlyList<FilterChip> StatusChips { get; init; }
    public required IReadOnlyList<FilterOption> Types { get; init; }
    public required IReadOnlyList<FilterOption> Departments { get; init; }
    public bool CanCreate { get; init; }
    public DateTime Now { get; init; } = DateTime.UtcNow;
}

// ------------------------------------------------------------------ Création

public sealed record TemplateCard(int Id, string TypeCode, string TypeName, string Icon, string Name, string? Description,
    int SectionCount, int ValidityMonths);

public sealed class DocumentForm
{
    public int TemplateId { get; set; }

    [Required(ErrorMessage = "Donnez un titre au document.")]
    [StringLength(200, MinimumLength = 5, ErrorMessage = "Entre 5 et 200 caractères.")]
    [Display(Name = "Titre")]
    public string Title { get; set; } = string.Empty;

    [Range(1, int.MaxValue, ErrorMessage = "Choisissez le département propriétaire.")]
    [Display(Name = "Département propriétaire")]
    public int DepartmentId { get; set; }

    [Display(Name = "Classification")]
    public Classification Classification { get; set; } = Classification.Internal;

    [Range(1, 120, ErrorMessage = "Entre 1 et 120 mois.")]
    [Display(Name = "Durée de validité (mois)")]
    public int ValidityMonths { get; set; } = 24;

    [StringLength(500)]
    [Display(Name = "Mots-clés")]
    public string? Keywords { get; set; }

    [Display(Name = "Départements concernés")]
    public List<int> AudienceDepartmentIds { get; set; } = [];

    [Display(Name = "Fonctions concernées")]
    public List<int> AudienceFunctionIds { get; set; } = [];

    [Display(Name = "Listes de diffusion")]
    public List<int> AudienceListIds { get; set; } = [];

    [Display(Name = "Approbateur final")]
    public string? ApproverId { get; set; }

    [Display(Name = "Réviseur HSSE")]
    public string? HsseReviewerId { get; set; }

    [Display(Name = "Documents liés")]
    public List<int> LinkedDocumentIds { get; set; } = [];

    /// <summary>« online » (rédaction dans l'éditeur) ou « import » (fichier PDF/DOCX source).</summary>
    public string Mode { get; set; } = "online";

    public IFormFile? SourceFile { get; set; }
}

public sealed record PersonOption(string Id, string Name, string? Detail);

public sealed class DocumentFormViewModel
{
    public required DocumentForm Form { get; init; }
    public required TemplateCard Template { get; init; }
    public required IReadOnlyList<FilterOption> Departments { get; init; }
    public required IReadOnlyList<(int Id, string Code)> DepartmentCodes { get; init; }
    public required IReadOnlyList<FilterOption> Functions { get; init; }
    public required IReadOnlyList<FilterOption> Lists { get; init; }
    public required IReadOnlyList<PersonOption> Approvers { get; init; }
    public required IReadOnlyList<PersonOption> HsseReviewers { get; init; }
    public required IReadOnlyList<FilterOption> LinkableDocuments { get; init; }
    public required string AuthorName { get; init; }
    public bool IsEdit { get; init; }
    public int? DocumentId { get; init; }
    public string? Code { get; init; }
}

// ------------------------------------------------------------------ Détail

public sealed record SectionView(string Key, string Title, string Html, bool Required);

public sealed record VersionRow(int Id, int Number, DocumentStatus Status, string AuthorName, DateTime CreatedAt,
    DateTime? PublishedAt, DateTime? EffectiveDate, string ChangeSummary, string? Hash, string? VerifiedBy, string? ApprovedBy,
    string? SourceFileName, Guid? SourceFileId);

public sealed record StepView(int Id, WorkflowStage Stage, int VersionNumber, string? AssigneeName, string? ActorName,
    string? OnBehalfOfName, DateTime StartedAt, DateTime? DueAt, DateTime? CompletedAt, WorkflowDecision? Decision, string? Comment,
    IReadOnlyList<(string Label, bool Checked, string? Note)> Checklist);

public sealed record CommentView(int Id, string AuthorName, string Body, DateTime CreatedAt, CommentKind Kind, string? SectionTitle,
    int? VersionNumber);

public sealed record SignatureRow(string Name, string? Department, SignatureStatus Status, DateTime? SignedAt,
    SignatureMethod? Method, bool HashMatches, int ReminderCount, bool Escalated);

public sealed record CampaignView(int Id, int VersionNumber, CampaignStatus Status, DateTime LaunchedAt, DateTime DueAt,
    int Total, int Signed, IReadOnlyList<SignatureRow> Rows, SignatureStatus? MyStatus, DateTime? MySignedAt)
{
    public int Rate => Total == 0 ? 0 : (int)Math.Round(100.0 * Signed / Total);
    public bool IsOverdue(DateTime now) => Status == CampaignStatus.Active && DueAt < now;
}

public sealed record EvidenceView(int Id, EvidenceType Type, string Title, string? Description, Guid FileId, string ContentType,
    string FileName, double? Latitude, double? Longitude, double? Accuracy, DateTime CapturedAt, string AuthorName)
{
    public bool IsImage => ContentType.StartsWith("image/", StringComparison.Ordinal);
}

public sealed record HistoryEntry(DateTime At, string? UserName, string Action, string Summary);

public sealed class DocumentDetailViewModel
{
    public required Document Document { get; init; }
    public required string Tab { get; init; }

    /// <summary>Version affichée dans l'onglet Contenu.</summary>
    public required DocumentVersion? Shown { get; init; }

    public DocumentVersion? Current { get; init; }
    public DocumentVersion? Working { get; init; }
    public required IReadOnlyList<SectionView> Sections { get; init; }
    public required IReadOnlyList<VersionRow> Versions { get; init; }
    public required IReadOnlyList<StepView> Steps { get; init; }
    public required IReadOnlyList<CommentView> Comments { get; init; }
    public CampaignView? Campaign { get; init; }
    public required IReadOnlyList<EvidenceView> Evidence { get; init; }
    public required IReadOnlyList<HistoryEntry> History { get; init; }
    public required IReadOnlyList<(string Code, string Title, int Id)> Links { get; init; }
    public required IReadOnlyList<string> AudienceLabels { get; init; }

    public bool CanViewWorking { get; init; }
    public bool CanEdit { get; init; }
    public bool CanRevise { get; init; }
    public bool CanArchive { get; init; }
    public bool CanSeeSignatures { get; init; }

    /// <summary>Libellé de l'étape que l'utilisateur peut traiter maintenant (null sinon).</summary>
    public string? PendingDecision { get; set; }
    public bool IsObsoleteView { get; init; }
    public string? Watermark { get; init; }
    public string OwnerName { get; init; } = string.Empty;
    public string? ApproverName { get; init; }
    public string? HsseReviewerName { get; init; }
    public DateTime Now { get; init; } = DateTime.UtcNow;
}

// ------------------------------------------------------------------ Éditeur

public sealed record EditorSection(string Key, string Title, string? Guidance, string Html, bool Required);

public sealed class EditorViewModel
{
    public required Document Document { get; init; }
    public required DocumentVersion Version { get; init; }
    public required IReadOnlyList<EditorSection> Sections { get; init; }
    public required string ChangeSummary { get; init; }
    public bool RequiresChangeSummary => Version.Number > 1;
    public IReadOnlyList<CommentView> ReviewComments { get; init; } = [];
    public string? SourceFileName { get; init; }
    public Guid? SourceFileId { get; init; }
}

public sealed class SaveDraftRequest
{
    public int VersionId { get; set; }
    public Guid RowVersion { get; set; }
    public string? ChangeSummary { get; set; }
    public Dictionary<string, string> Sections { get; set; } = [];
}

public sealed class CompareViewModel
{
    public required Document Document { get; init; }
    public required IReadOnlyList<(int Number, DocumentStatus Status)> Versions { get; init; }
    public required int From { get; init; }
    public required int To { get; init; }
    public required IReadOnlyList<VersionDiff.SectionDiff> Sections { get; init; }
}

// ------------------------------------------------------------------ Validation

public sealed record ChecklistRow(int Id, string Label, string? Description, bool Required, bool Checked, string? Note);

public sealed class ValidationViewModel
{
    public required Document Document { get; init; }
    public required DocumentVersion Version { get; init; }
    public required WorkflowStep Step { get; init; }
    public required IReadOnlyList<SectionView> Sections { get; init; }
    public required IReadOnlyList<ChecklistRow> Checklist { get; init; }
    public required IReadOnlyList<CommentView> Remarks { get; init; }
    public required string AuthorName { get; init; }
    public string? OnBehalfOfName { get; init; }
    public int? CurrentVersionNumber { get; init; }
    public string? Comment { get; init; }
    public string? SectionKey { get; init; }
    public string? Error { get; init; }
    public DateTime Now { get; init; } = DateTime.UtcNow;
    public bool IsHsse => Step.Stage == WorkflowStage.HsseReview;
    public bool IsFinal => Step.Stage == WorkflowStage.FinalApproval;
}

// ------------------------------------------------------------------ Lecture et signature

public sealed class ReadViewModel
{
    public required HSSE.Services.Reading.ReadContext Context { get; init; }
    public required IReadOnlyList<SectionView> Sections { get; init; }
    public int ElapsedSeconds { get; init; }
    public bool SealValid { get; init; }
    public string? Watermark { get; init; }
    public DateTime Now { get; init; } = DateTime.UtcNow;
    public bool IsSigned => Context.Signature.Status == SignatureStatus.Signed;
    public bool IsOverdue => !IsSigned && Context.Campaign.DueAt < Now;
}

public sealed class ToSignViewModel
{
    public required IReadOnlyList<HSSE.Services.Reading.ToSignItem> Items { get; init; }
    public DateTime Now { get; init; } = DateTime.UtcNow;
}

// ------------------------------------------------------------------ Évidences

public sealed class EvidenceGalleryViewModel
{
    public required HSSE.Services.Evidences.EvidenceFilter Filter { get; init; }
    public required IReadOnlyList<HSSE.Services.Evidences.EvidenceCard> Items { get; init; }
    public required PageInfo Paging { get; init; }
    public required IReadOnlyDictionary<EvidenceType, int> Counts { get; init; }
    public required IReadOnlyList<FilterOption> Departments { get; init; }
    public string? DocumentTitle { get; init; }
    public DateTime Now { get; init; } = DateTime.UtcNow;

    public string Url(int? page = null, string? type = null, bool keepType = true)
    {
        var f = Filter;
        var values = new Dictionary<string, string?>
        {
            ["type"] = keepType ? type ?? f.Type : type, ["dept"] = f.Dept, ["document"] = f.Document?.ToString(),
            ["du"] = f.Du, ["au"] = f.Au, ["miennes"] = f.Miennes ? "true" : null,
            ["page"] = page is null or 1 ? null : page.ToString(),
        };
        var query = string.Join("&", values.Where(v => !string.IsNullOrEmpty(v.Value)).Select(v => $"{v.Key}={Uri.EscapeDataString(v.Value!)}"));
        return "/evidences" + (query.Length > 0 ? "?" + query : "");
    }
}

public sealed class EvidenceFormViewModel
{
    public required IReadOnlyList<FilterOption> Documents { get; init; }
    public int? DocumentId { get; init; }
}

// ------------------------------------------------------------------ Pilotage

public sealed class SteeringViewModel
{
    public string? Department { get; init; }
    public required IReadOnlyList<FilterOption> Departments { get; init; }
    public required HSSE.Services.Reports.DashboardData Data { get; init; }
}

// ------------------------------------------------------------------ Rapports et audit

public sealed class ReportsViewModel
{
    public required HSSE.Services.Reports.ReportFilter Filter { get; init; }
    public required HSSE.Services.Reports.ReportTable Report { get; init; }
    public required int Total { get; init; }
    public required int PreviewRows { get; init; }
    public required IReadOnlyList<HSSE.Services.Reports.ReportDefinition> Definitions { get; init; }
    public required IReadOnlyList<FilterOption> Departments { get; init; }
    public required IReadOnlyList<FilterOption> Types { get; init; }

    /// <summary>Paramètres de la requête courante, réutilisés pour les liens d'export.</summary>
    public string Query(string? type = null)
    {
        var f = Filter;
        var values = new Dictionary<string, string?>
        {
            ["type"] = type ?? f.Type, ["dept"] = f.Dept, ["doctype"] = f.DocType, ["statut"] = f.Statut, ["par"] = f.Par,
            ["horizon"] = (type ?? f.Type) == "a-reviser" ? f.Horizon.ToString() : null,
            ["du"] = f.Du, ["au"] = f.Au, ["action"] = f.Action, ["utilisateur"] = f.Utilisateur, ["q"] = f.Q,
        };
        return string.Join("&", values.Where(v => !string.IsNullOrEmpty(v.Value)).Select(v => $"{v.Key}={Uri.EscapeDataString(v.Value!)}"));
    }
}

public sealed class AuditViewModel
{
    public required HSSE.Services.Reports.ReportFilter Filter { get; init; }
    public required IReadOnlyList<AuditLog> Items { get; init; }
    public required PageInfo Paging { get; init; }

    public string Url(int page)
    {
        var f = Filter;
        var values = new Dictionary<string, string?>
        {
            ["du"] = f.Du, ["au"] = f.Au, ["action"] = f.Action, ["utilisateur"] = f.Utilisateur, ["q"] = f.Q,
            ["page"] = page == 1 ? null : page.ToString(),
        };
        var query = string.Join("&", values.Where(v => !string.IsNullOrEmpty(v.Value)).Select(v => $"{v.Key}={Uri.EscapeDataString(v.Value!)}"));
        return "/audit" + (query.Length > 0 ? "?" + query : "");
    }

    public string ExportQuery => Url(1).Replace("/audit", "").TrimStart('?');
}
