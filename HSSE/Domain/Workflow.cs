namespace HSSE.Domain;

/// <summary>Une étape du circuit de validation : qui devait agir, qui a agi, quand, avec quelle décision.</summary>
public sealed class WorkflowStep
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public Document? Document { get; set; }
    public int VersionId { get; set; }
    public DocumentVersion? Version { get; set; }

    public WorkflowStage Stage { get; set; }

    /// <summary>Personne attendue (null : tout porteur du rôle de l'étape).</summary>
    public string? AssigneeId { get; set; }
    public ApplicationUser? Assignee { get; set; }

    /// <summary>Personne qui a effectivement décidé.</summary>
    public string? ActorId { get; set; }
    public ApplicationUser? Actor { get; set; }

    /// <summary>Renseigné quand l'acteur agissait par délégation.</summary>
    public string? OnBehalfOfId { get; set; }
    public ApplicationUser? OnBehalfOf { get; set; }

    public DateTime StartedAt { get; set; }

    /// <summary>Échéance SLA de l'étape.</summary>
    public DateTime? DueAt { get; set; }

    public DateTime? CompletedAt { get; set; }
    public WorkflowDecision? Decision { get; set; }
    public string? Comment { get; set; }

    public List<HsseChecklistResult> ChecklistResults { get; } = [];

    public bool IsOpen => CompletedAt is null;
    public TimeSpan? Duration => CompletedAt - StartedAt;
    public bool IsOverdue(DateTime nowUtc) => DueAt is { } due && (CompletedAt ?? nowUtc) > due;
}

public sealed class ReviewComment : IHasTimestamps, ISoftDeletable
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public Document? Document { get; set; }
    public int? VersionId { get; set; }
    public DocumentVersion? Version { get; set; }

    public CommentKind Kind { get; set; } = CommentKind.Discussion;

    /// <summary>Section commentée (clé de section), null pour un commentaire général.</summary>
    public string? SectionKey { get; set; }

    public int? ParentId { get; set; }

    public required string AuthorId { get; set; }
    public ApplicationUser? Author { get; set; }

    public required string Body { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public bool IsDeleted { get; set; }
}

/// <summary>Point de contrôle de la revue HSSE (configurable par le gestionnaire documentaire).</summary>
public sealed class HsseChecklistItem : ISoftDeletable
{
    public int Id { get; set; }
    public required string Label { get; set; }
    public string? Description { get; set; }
    public bool IsRequired { get; set; } = true;

    /// <summary>Limite le point à un type de document ; null = tous.</summary>
    public int? DocumentTypeId { get; set; }

    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsDeleted { get; set; }
}

public sealed class HsseChecklistResult
{
    public int Id { get; set; }
    public int WorkflowStepId { get; set; }
    public int ItemId { get; set; }
    public HsseChecklistItem? Item { get; set; }
    public bool Checked { get; set; }
    public string? Note { get; set; }
}

/// <summary>Délégation de validation pendant une absence.</summary>
public sealed class Delegation : IHasTimestamps
{
    public int Id { get; set; }
    public required string FromUserId { get; set; }
    public ApplicationUser? FromUser { get; set; }
    public required string ToUserId { get; set; }
    public ApplicationUser? ToUser { get; set; }

    /// <summary>Étape couverte ; null = toutes les étapes du délégant.</summary>
    public WorkflowStage? Stage { get; set; }

    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }
    public string? Reason { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime? RevokedAt { get; set; }

    public bool IsActive(DateTime nowUtc) => RevokedAt is null && StartsAt <= nowUtc && nowUtc < EndsAt;
}

/// <summary>Transition refusée par la machine à états (message affichable tel quel).</summary>
public sealed class WorkflowException(string message) : InvalidOperationException(message);

/// <summary>
/// Machine à états du circuit documentaire. Pure : aucune dépendance, aucune base.
/// Brouillon → Soumis → Validation hiérarchique → Revue HSSE → Approbation finale → Publié → Obsolète / Archivé,
/// avec retour au rédacteur (Modifications demandées) ou refus (Rejeté) à chaque étape de revue.
/// </summary>
public static class DocumentWorkflow
{
    private static readonly Dictionary<(DocumentStatus From, WorkflowAction Action), DocumentStatus> Transitions = new()
    {
        [(DocumentStatus.Draft, WorkflowAction.Submit)] = DocumentStatus.Submitted,
        [(DocumentStatus.ChangesRequested, WorkflowAction.Submit)] = DocumentStatus.Submitted,

        [(DocumentStatus.Submitted, WorkflowAction.StartLineValidation)] = DocumentStatus.LineValidation,
        [(DocumentStatus.Submitted, WorkflowAction.Approve)] = DocumentStatus.HsseReview,
        [(DocumentStatus.Submitted, WorkflowAction.RequestChanges)] = DocumentStatus.ChangesRequested,
        [(DocumentStatus.Submitted, WorkflowAction.Reject)] = DocumentStatus.Rejected,

        [(DocumentStatus.LineValidation, WorkflowAction.Approve)] = DocumentStatus.HsseReview,
        [(DocumentStatus.LineValidation, WorkflowAction.RequestChanges)] = DocumentStatus.ChangesRequested,
        [(DocumentStatus.LineValidation, WorkflowAction.Reject)] = DocumentStatus.Rejected,

        [(DocumentStatus.HsseReview, WorkflowAction.Approve)] = DocumentStatus.FinalApproval,
        [(DocumentStatus.HsseReview, WorkflowAction.RequestChanges)] = DocumentStatus.ChangesRequested,
        [(DocumentStatus.HsseReview, WorkflowAction.Reject)] = DocumentStatus.Rejected,

        // L'approbation finale publie automatiquement.
        [(DocumentStatus.FinalApproval, WorkflowAction.Approve)] = DocumentStatus.Published,
        [(DocumentStatus.FinalApproval, WorkflowAction.Publish)] = DocumentStatus.Published,
        [(DocumentStatus.FinalApproval, WorkflowAction.RequestChanges)] = DocumentStatus.ChangesRequested,
        [(DocumentStatus.FinalApproval, WorkflowAction.Reject)] = DocumentStatus.Rejected,

        [(DocumentStatus.Published, WorkflowAction.MakeObsolete)] = DocumentStatus.Obsolete,
        [(DocumentStatus.Published, WorkflowAction.Archive)] = DocumentStatus.Archived,
        [(DocumentStatus.Obsolete, WorkflowAction.Archive)] = DocumentStatus.Archived,
        [(DocumentStatus.Rejected, WorkflowAction.Archive)] = DocumentStatus.Archived,
        [(DocumentStatus.Draft, WorkflowAction.Archive)] = DocumentStatus.Archived,
    };

    public static bool CanApply(DocumentStatus from, WorkflowAction action) => Transitions.ContainsKey((from, action));

    /// <summary>État suivant, ou <see cref="WorkflowException"/> avec un message clair si la transition est interdite.</summary>
    public static DocumentStatus Apply(DocumentStatus from, WorkflowAction action) =>
        Transitions.TryGetValue((from, action), out var to)
            ? to
            : throw new WorkflowException(
                $"Action « {Labels.Action(action)} » impossible : le document est « {Labels.Status(from)} ».");

    public static IEnumerable<WorkflowAction> AllowedActions(DocumentStatus from) =>
        Transitions.Keys.Where(k => k.From == from).Select(k => k.Action);

    /// <summary>Étape de revue correspondant à un état (null hors circuit).</summary>
    public static WorkflowStage? StageOf(DocumentStatus status) => status switch
    {
        DocumentStatus.Submitted or DocumentStatus.LineValidation => WorkflowStage.LineValidation,
        DocumentStatus.HsseReview => WorkflowStage.HsseReview,
        DocumentStatus.FinalApproval => WorkflowStage.FinalApproval,
        _ => null,
    };

    /// <summary>Une décision de refus exige un commentaire.</summary>
    public static bool RequiresComment(WorkflowAction action) =>
        action is WorkflowAction.RequestChanges or WorkflowAction.Reject;

    public static bool IsInReview(DocumentStatus status) =>
        status is DocumentStatus.Submitted or DocumentStatus.LineValidation
            or DocumentStatus.HsseReview or DocumentStatus.FinalApproval;

    /// <summary>Le rédacteur peut encore modifier le contenu.</summary>
    public static bool IsEditable(DocumentStatus status) =>
        status is DocumentStatus.Draft or DocumentStatus.ChangesRequested;
}
