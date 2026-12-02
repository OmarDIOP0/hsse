namespace HSSE.Domain;

/// <summary>Campagne de lecture créée à la publication d'une version.</summary>
public sealed class ReadingCampaign : IHasTimestamps
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public Document? Document { get; set; }
    public int VersionId { get; set; }
    public DocumentVersion? Version { get; set; }

    public CampaignStatus Status { get; set; } = CampaignStatus.Active;
    public DateTime LaunchedAt { get; set; }
    public DateTime DueAt { get; set; }
    public string? LaunchedById { get; set; }
    public DateTime? ClosedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }

    public List<ReadSignature> Signatures { get; } = [];
}

/// <summary>
/// Demande de lecture d'un employé, puis sa signature : preuve de la version lue (empreinte SHA-256),
/// date UTC, adresse IP, appareil, mode de confirmation d'identité.
/// </summary>
public sealed class ReadSignature
{
    public int Id { get; set; }
    public int CampaignId { get; set; }
    public ReadingCampaign? Campaign { get; set; }

    public required string UserId { get; set; }
    public ApplicationUser? User { get; set; }

    public SignatureStatus Status { get; set; } = SignatureStatus.Pending;
    public DateTime? OpenedAt { get; set; }
    public DateTime? SignedAt { get; set; }
    public SignatureMethod? Method { get; set; }

    /// <summary>Empreinte de la version signée (copie figée au moment de la signature).</summary>
    public string? VersionHash { get; set; }

    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public int? ReadSeconds { get; set; }
    public bool ScrolledToEnd { get; set; }

    /// <summary>Signature manuscrite facultative (PNG).</summary>
    public Guid? SignatureImageId { get; set; }

    /// <summary>Prestataire qui a scellé la preuve (« DocuFlow » en interne ; plus tard un prestataire qualifié).</summary>
    public string? SealProvider { get; set; }

    /// <summary>Sceau de la preuve (utilisateur, version, empreinte, date) : toute modification ultérieure le rend invalide.</summary>
    public string? Seal { get; set; }

    public DateTime? LastReminderAt { get; set; }
    public int ReminderCount { get; set; }
    public DateTime? EscalatedAt { get; set; }
}

/// <summary>Évidence terrain (photo géolocalisée, rapport, compte-rendu, justificatif).</summary>
public sealed class Evidence : ISoftDeletable, IHasTimestamps
{
    public int Id { get; set; }

    /// <summary>Identifiant généré par le navigateur : une évidence envoyée deux fois (hors ligne) n'est créée qu'une fois.</summary>
    public Guid ClientId { get; set; } = Guid.NewGuid();

    public int? DocumentId { get; set; }
    public Document? Document { get; set; }

    public EvidenceType Type { get; set; }
    public required string Title { get; set; }
    public string? Description { get; set; }

    public Guid FileId { get; set; }
    public StoredFile? File { get; set; }

    public double? Latitude { get; set; }
    public double? Longitude { get; set; }

    /// <summary>Précision GPS en mètres.</summary>
    public double? Accuracy { get; set; }

    /// <summary>Moment de la prise de vue (appareil), distinct de l'enregistrement.</summary>
    public DateTime CapturedAt { get; set; }

    public required string AuthorId { get; set; }
    public ApplicationUser? Author { get; set; }

    public int? DepartmentId { get; set; }
    public Department? Department { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; }
}

/// <summary>Métadonnées d'un fichier ; le contenu est dans <see cref="StoredFileContent"/> (base) ou sur disque.</summary>
public sealed class StoredFile
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Nom d'origine (affichage, téléchargement).</summary>
    public required string OriginalName { get; set; }

    /// <summary>Nom régénéré côté serveur (jamais le nom fourni par l'utilisateur).</summary>
    public required string StoredName { get; set; }

    public required string ContentType { get; set; }
    public long Size { get; set; }
    public required string Sha256 { get; set; }

    /// <summary>Fournisseur de stockage : Database, LocalDisk (plus tard AzureBlob, S3).</summary>
    public required string Provider { get; set; }

    public string? UploadedById { get; set; }

    /// <summary>Document auquel le fichier appartient (image insérée, fichier source) : sert au contrôle d'accès.</summary>
    public int? DocumentId { get; set; }

    public DateTime CreatedAt { get; set; }
}

public sealed class StoredFileContent
{
    public Guid FileId { get; set; }
    public required byte[] Data { get; set; }
}

public sealed class Notification
{
    public long Id { get; set; }
    public required string UserId { get; set; }
    public NotificationType Type { get; set; }
    public NotificationSeverity Severity { get; set; } = NotificationSeverity.Info;
    public required string Title { get; set; }
    public string? Body { get; set; }

    /// <summary>Lien direct vers l'action (chemin local).</summary>
    public string? Url { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime? ReadAt { get; set; }

    /// <summary>Clé de déduplication (ex. « expiry:12:15 ») : une alerte n'est créée qu'une fois.</summary>
    public string? DedupKey { get; set; }
}

/// <summary>Boîte d'envoi : chaque e-mail est d'abord enregistré, puis envoyé par la tâche de fond.</summary>
public sealed class EmailOutbox
{
    public long Id { get; set; }
    public required string To { get; set; }
    public required string Subject { get; set; }
    public required string HtmlBody { get; set; }
    public string? TextBody { get; set; }
    public EmailStatus Status { get; set; } = EmailStatus.Pending;
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public string? DedupKey { get; set; }
}

public sealed class PushSubscription
{
    public int Id { get; set; }
    public required string UserId { get; set; }
    public required string Endpoint { get; set; }
    public required string P256dh { get; set; }
    public required string Auth { get; set; }
    public string? UserAgent { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class DistributionList : ISoftDeletable, IHasTimestamps
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public List<DistributionListMember> Members { get; } = [];
}

public sealed class DistributionListMember
{
    public int DistributionListId { get; set; }
    public required string UserId { get; set; }
    public ApplicationUser? User { get; set; }
}

/// <summary>Journal d'audit immuable (ajout seulement : toute modification est refusée par le contexte).</summary>
public sealed class AuditLog
{
    public long Id { get; set; }
    public DateTime OccurredAt { get; set; }
    public string? UserId { get; set; }

    /// <summary>Nom figé au moment de l'action (lisible même si le compte change).</summary>
    public string? UserName { get; set; }

    /// <summary>Code de l'action (voir <see cref="AuditActions"/>).</summary>
    public required string Action { get; set; }

    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
    public required string Summary { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }

    /// <summary>Détails complémentaires (JSON).</summary>
    public string? Data { get; set; }
}

public static class AuditActions
{
    public const string SignIn = "auth.sign_in";
    public const string SignInFailed = "auth.sign_in_failed";
    public const string SignOut = "auth.sign_out";
    public const string DocumentViewed = "document.viewed";
    public const string DocumentCreated = "document.created";
    public const string DocumentUpdated = "document.updated";
    public const string VersionCreated = "document.version_created";
    public const string WorkflowTransition = "workflow.transition";
    public const string Published = "document.published";
    public const string Signed = "signature.signed";
    public const string FileDownloaded = "file.downloaded";
    public const string ReportExported = "report.exported";
    public const string EvidenceAdded = "evidence.added";
    public const string EvidenceRemoved = "evidence.removed";
    public const string RightsChanged = "user.rights_changed";
    public const string SettingsChanged = "settings.changed";
}

/// <summary>Paramètre applicatif modifiable par l'administration (SLA, rappels, codification…).</summary>
public sealed class AppSetting
{
    public required string Key { get; set; }
    public required string Value { get; set; }
    public string? Description { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string? UpdatedById { get; set; }
}

public static class SettingKeys
{
    public const string SlaLineValidationDays = "Sla.LineValidation.Days";
    public const string SlaHsseReviewDays = "Sla.HsseReview.Days";
    public const string SlaFinalApprovalDays = "Sla.FinalApproval.Days";
    public const string ReadingDueDays = "Reading.DueDays";
    public const string ReadingMinSeconds = "Reading.MinSeconds";
    public const string ReminderDaysBefore = "Reminders.DaysBefore";
    public const string ReminderDaysAfter = "Reminders.DaysAfter";
    public const string ReminderWeeklyAfterDue = "Reminders.WeeklyAfterDue";
    public const string ExpiryAlertDays = "Expiry.AlertDays";
    public const string CodePrefix = "Codification.Prefix";
    public const string CodeDigits = "Codification.Digits";
    public const string OrganizationName = "Organization.Name";
}
