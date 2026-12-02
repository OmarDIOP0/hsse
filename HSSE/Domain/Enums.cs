namespace HSSE.Domain;

/// <summary>États d'une version de document (et du document, qui reflète sa version de travail).</summary>
public enum DocumentStatus
{
    Draft,
    Submitted,
    LineValidation,
    HsseReview,
    FinalApproval,
    ChangesRequested,
    Rejected,
    Published,
    Obsolete,
    Archived,
}

public enum Classification
{
    Internal,
    Restricted,
    Confidential,
}

/// <summary>Étapes du circuit de validation.</summary>
public enum WorkflowStage
{
    Submission,
    LineValidation,
    HsseReview,
    FinalApproval,
    Publication,
}

/// <summary>Actions possibles sur le circuit (la machine à états dit lesquelles sont permises).</summary>
public enum WorkflowAction
{
    Submit,
    StartLineValidation,
    Approve,
    RequestChanges,
    Reject,
    Publish,
    MakeObsolete,
    Archive,
}

public enum WorkflowDecision
{
    Submitted,
    Approved,
    ChangesRequested,
    Rejected,
    Published,
}

public enum AudienceType
{
    Department,
    JobFunction,
    User,
    DistributionList,
}

public enum CommentKind
{
    /// <summary>Remarque de revue (validation, revue HSSE, approbation).</summary>
    Review,

    /// <summary>Fil de communication interdépartementale.</summary>
    Discussion,
}

public enum CampaignStatus
{
    Active,
    Closed,
}

public enum SignatureStatus
{
    Pending,
    Signed,
}

public enum SignatureMethod
{
    Password,
    Pin,
}

public enum EvidenceType
{
    Photo,
    InterventionReport,
    MeetingMinutes,
    SupportingDocument,
}

public enum NotificationSeverity
{
    Info,
    Success,
    Warning,
    Danger,
}

public enum NotificationType
{
    WorkflowTask,
    WorkflowDecision,
    Publication,
    SignatureRequest,
    SignatureReminder,
    ExpiryAlert,
    SlaOverdue,
    Mention,
    System,
}

public enum EmailStatus
{
    Pending,
    Sent,
    Failed,
}
