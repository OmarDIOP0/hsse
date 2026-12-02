namespace HSSE.Domain;

/// <summary>Horodatage renseigné automatiquement à l'enregistrement (UTC).</summary>
public interface IHasTimestamps
{
    DateTime CreatedAt { get; set; }
    DateTime? UpdatedAt { get; set; }
}

/// <summary>Type documentaire : POL, PRO, INS, MOP, FOR, RAP, PLN.</summary>
public sealed class DocumentType : ISoftDeletable
{
    public int Id { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public string Icon { get; set; } = "file-text";
    public int DefaultValidityMonths { get; set; } = 24;
    public int SortOrder { get; set; }
    public bool IsDeleted { get; set; }
}

/// <summary>Modèle standardisé conforme à la procédure de maîtrise documentaire.</summary>
public sealed class DocumentTemplate : ISoftDeletable, IHasTimestamps
{
    public int Id { get; set; }
    public int DocumentTypeId { get; set; }
    public DocumentType? DocumentType { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }

    /// <summary>Révision du modèle lui-même (ex. « Rév. 2 »).</summary>
    public int Revision { get; set; } = 1;

    public bool IsActive { get; set; } = true;
    public bool IsDeleted { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public List<TemplateSection> Sections { get; } = [];
}

public sealed class TemplateSection
{
    public int Id { get; set; }
    public int TemplateId { get; set; }

    /// <summary>Clé stable (objet, domaine, references…) partagée avec les sections des versions.</summary>
    public required string Key { get; set; }

    public required string Title { get; set; }

    /// <summary>Aide affichée au rédacteur dans l'éditeur.</summary>
    public string? Guidance { get; set; }

    /// <summary>Contenu pré-rempli au démarrage d'un document.</summary>
    public string DefaultHtml { get; set; } = string.Empty;

    public bool IsRequired { get; set; } = true;
    public int SortOrder { get; set; }
}

public sealed class Document : ISoftDeletable, IHasTimestamps
{
    public int Id { get; set; }

    /// <summary>Codification DPW-DKR-{DEPT}-{TYPE}-{NNN}, attribuée à la création.</summary>
    public required string Code { get; set; }

    public required string Title { get; set; }

    public int DocumentTypeId { get; set; }
    public DocumentType? DocumentType { get; set; }

    public int DepartmentId { get; set; }
    public Department? Department { get; set; }

    public int? TemplateId { get; set; }
    public DocumentTemplate? Template { get; set; }

    public Classification Classification { get; set; } = Classification.Internal;

    /// <summary>État de la version de travail (ou de la version publiée s'il n'y a pas de révision en cours).</summary>
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;

    /// <summary>Dernière version publiée (consultée par les employés). Nulle tant que rien n'est publié.</summary>
    public int? CurrentVersionId { get; set; }
    public DocumentVersion? CurrentVersion { get; set; }

    public required string OwnerId { get; set; }
    public ApplicationUser? Owner { get; set; }

    /// <summary>Approbateur final désigné.</summary>
    public string? ApproverId { get; set; }
    public ApplicationUser? Approver { get; set; }

    /// <summary>Réviseur HSSE désigné (sinon tout réviseur HSSE peut traiter la revue).</summary>
    public string? HsseReviewerId { get; set; }
    public ApplicationUser? HsseReviewer { get; set; }

    public int ValidityMonths { get; set; } = 24;
    public DateTime? ExpiresAt { get; set; }
    public DateTime? NextReviewAt { get; set; }

    /// <summary>Mots-clés séparés par des virgules (recherche plein texte).</summary>
    public string Keywords { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime? ArchivedAt { get; set; }
    public bool IsDeleted { get; set; }

    /// <summary>Jeton de concurrence optimiste, renouvelé à chaque modification (portable sur les 3 bases).</summary>
    public Guid RowVersion { get; set; } = Guid.NewGuid();

    public List<DocumentVersion> Versions { get; } = [];
    public List<DocumentAudience> Audiences { get; } = [];
    public List<DocumentLink> Links { get; } = [];
}

public sealed class DocumentVersion : IHasTimestamps
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public Document? Document { get; set; }

    public int Number { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;

    /// <summary>Nature des changements (obligatoire à partir de la v2).</summary>
    public string ChangeSummary { get; set; } = string.Empty;

    /// <summary>Fichier importé (PDF/DOCX) utilisé comme document source au lieu de la rédaction en ligne.</summary>
    public Guid? SourceFileId { get; set; }
    public StoredFile? SourceFile { get; set; }

    /// <summary>Empreinte SHA-256 du contenu figé (sections + fichier source), en hexadécimal.</summary>
    public string? ContentHash { get; set; }

    public required string AuthorId { get; set; }
    public ApplicationUser? Author { get; set; }

    public string? VerifiedById { get; set; }
    public ApplicationUser? VerifiedBy { get; set; }

    public string? ApprovedById { get; set; }
    public ApplicationUser? ApprovedBy { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public DateTime? PublishedAt { get; set; }

    /// <summary>Date d'application indiquée dans le cartouche.</summary>
    public DateTime? EffectiveDate { get; set; }

    public DateTime? ObsoletedAt { get; set; }

    public List<DocumentVersionSection> Sections { get; } = [];
}

/// <summary>Contenu d'une section (HTML nettoyé) pour une version donnée.</summary>
public sealed class DocumentVersionSection
{
    public int Id { get; set; }
    public int VersionId { get; set; }
    public required string Key { get; set; }
    public required string Title { get; set; }
    public string Html { get; set; } = string.Empty;
    public int SortOrder { get; set; }
}

/// <summary>Population concernée (départements, fonctions, personnes, listes de diffusion).</summary>
public sealed class DocumentAudience
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public AudienceType Type { get; set; }

    public int? DepartmentId { get; set; }
    public Department? Department { get; set; }

    public int? JobFunctionId { get; set; }
    public JobFunction? JobFunction { get; set; }

    public string? UserId { get; set; }
    public ApplicationUser? User { get; set; }

    public int? DistributionListId { get; set; }
    public DistributionList? DistributionList { get; set; }
}

public sealed class DocumentLink
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public int LinkedDocumentId { get; set; }
    public Document? LinkedDocument { get; set; }
}

/// <summary>Compteur de codification par département et type (DPW-DKR-HSSE-PRO-012).</summary>
public sealed class CodeSequence
{
    public int Id { get; set; }
    public int DepartmentId { get; set; }
    public int DocumentTypeId { get; set; }
    public int LastNumber { get; set; }
}
