namespace HSSE.Domain;

/// <summary>Libellés français des énumérations (les codes restent en anglais en base).</summary>
public static class Labels
{
    public static string Status(DocumentStatus status) => status switch
    {
        DocumentStatus.Draft => "Brouillon",
        DocumentStatus.Submitted => "Soumis",
        DocumentStatus.LineValidation => "Validation hiérarchique",
        DocumentStatus.HsseReview => "Revue HSSE",
        DocumentStatus.FinalApproval => "Approbation finale",
        DocumentStatus.ChangesRequested => "Modifications demandées",
        DocumentStatus.Rejected => "Rejeté",
        DocumentStatus.Published => "Publié",
        DocumentStatus.Obsolete => "Obsolète",
        DocumentStatus.Archived => "Archivé",
        _ => status.ToString(),
    };

    /// <summary>Classe CSS du badge de statut.</summary>
    public static string StatusBadge(DocumentStatus status) => status switch
    {
        DocumentStatus.Draft or DocumentStatus.Archived => "badge--draft",
        DocumentStatus.Submitted or DocumentStatus.LineValidation or DocumentStatus.HsseReview
            or DocumentStatus.FinalApproval => "badge--review",
        DocumentStatus.ChangesRequested => "badge--sign",
        DocumentStatus.Rejected => "badge--danger",
        DocumentStatus.Published => "badge--published",
        DocumentStatus.Obsolete => "badge--obsolete",
        _ => "",
    };

    public static string Classification(Classification classification) => classification switch
    {
        Domain.Classification.Internal => "Public interne",
        Domain.Classification.Restricted => "Restreint",
        Domain.Classification.Confidential => "Confidentiel",
        _ => classification.ToString(),
    };

    public static string Stage(WorkflowStage stage) => stage switch
    {
        WorkflowStage.Submission => "Soumission",
        WorkflowStage.LineValidation => "Validation hiérarchique",
        WorkflowStage.HsseReview => "Revue HSSE",
        WorkflowStage.FinalApproval => "Approbation finale",
        WorkflowStage.Publication => "Publication",
        _ => stage.ToString(),
    };

    public static string Action(WorkflowAction action) => action switch
    {
        WorkflowAction.Submit => "Soumettre",
        WorkflowAction.StartLineValidation => "Ouvrir la validation",
        WorkflowAction.Approve => "Valider",
        WorkflowAction.RequestChanges => "Demander des modifications",
        WorkflowAction.Reject => "Rejeter",
        WorkflowAction.Publish => "Publier",
        WorkflowAction.MakeObsolete => "Rendre obsolète",
        WorkflowAction.Archive => "Archiver",
        _ => action.ToString(),
    };

    public static string Decision(WorkflowDecision decision) => decision switch
    {
        WorkflowDecision.Submitted => "Soumis",
        WorkflowDecision.Approved => "Validé",
        WorkflowDecision.ChangesRequested => "Modifications demandées",
        WorkflowDecision.Rejected => "Rejeté",
        WorkflowDecision.Published => "Publié",
        _ => decision.ToString(),
    };

    public static string Evidence(EvidenceType type) => type switch
    {
        EvidenceType.Photo => "Photo terrain",
        EvidenceType.InterventionReport => "Rapport d'intervention",
        EvidenceType.MeetingMinutes => "Compte-rendu de réunion",
        EvidenceType.SupportingDocument => "Justificatif",
        _ => type.ToString(),
    };
}
