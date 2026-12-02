using System.Text.RegularExpressions;
using HSSE.Data;
using HSSE.Domain;
using HSSE.Services.Documents;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services.Workflow;

/// <summary>Décision d'un valideur sur l'étape en cours.</summary>
public sealed class DecisionRequest
{
    public WorkflowAction Action { get; set; }
    public string? Comment { get; set; }
    public string? SectionKey { get; set; }

    /// <summary>Points de la checklist HSSE cochés (identifiants).</summary>
    public List<int> Checked { get; set; } = [];

    public Dictionary<int, string?> Notes { get; set; } = [];
}

/// <summary>
/// Circuit documentaire : soumission → validation hiérarchique → revue HSSE → approbation finale → publication automatique.
/// Chaque transition passe par la machine à états <see cref="DocumentWorkflow"/> (transition interdite = message clair),
/// est tracée dans <see cref="WorkflowStep"/> (qui, quand, décision, commentaire, durée), notifie la personne suivante
/// (cloche + e-mail) et écrit le journal d'audit. Un rédacteur ne valide jamais son propre document.
/// </summary>
public sealed partial class WorkflowService(
    AppDbContext db,
    CurrentUser user,
    DocumentAccess access,
    ISettingsService settings,
    NotificationService notifications,
    HSSE.Services.Reading.ReadingService reading,
    AuditService audit)
{
    // ------------------------------------------------------------------ Soumission

    public async Task<OperationResult<Document>> SubmitAsync(int documentId, CancellationToken ct = default)
    {
        var document = await db.Documents.Include(d => d.Versions).ThenInclude(v => v.Sections)
            .Include(d => d.Template).ThenInclude(t => t!.Sections)
            .FirstOrDefaultAsync(d => d.Id == documentId, ct);
        if (document is null) return OperationResult<Document>.Fail("Document introuvable.");

        var version = document.Versions.Where(v => DocumentAccess.IsWorking(v.Status)).MaxBy(v => v.Number);
        if (version is null || !access.CanEdit(document, version))
            return OperationResult<Document>.Denied("Ce document ne peut pas être soumis par vous dans son état actuel.");

        // Contrôles de complétude : une section obligatoire vide ou laissée au texte d'exemple du modèle est incomplète.
        if (version.SourceFileId is null && document.Template is not null)
        {
            var required = document.Template.Sections.Where(s => s.IsRequired)
                .ToDictionary(s => s.Key, s => s.DefaultHtml.Contains('…') ? TextOf(s.DefaultHtml) : null);
            var empty = version.Sections
                .Where(s => required.TryGetValue(s.Key, out var placeholder)
                            && (TextOf(s.Html).Length == 0 || (placeholder is not null && TextOf(s.Html) == placeholder)))
                .Select(s => s.Title).ToList();
            if (empty.Count > 0)
                return OperationResult<Document>.Fail($"Sections obligatoires à compléter : {string.Join(", ", empty)}.");
        }
        if (version.Number > 1 && string.IsNullOrWhiteSpace(version.ChangeSummary))
            return OperationResult<Document>.Fail("Indiquez la nature des changements de cette révision.");
        if (version.Number == 1 && string.IsNullOrWhiteSpace(version.ChangeSummary))
            version.ChangeSummary = "Création du document.";

        var from = version.Status;
        DocumentStatus next;
        try
        {
            next = DocumentWorkflow.Apply(from, WorkflowAction.Submit);
        }
        catch (WorkflowException e)
        {
            return OperationResult<Document>.Fail(e.Message);
        }

        var now = DateTime.UtcNow;
        string? sourceHash = null;
        if (version.SourceFileId is { } fileId)
        {
            sourceHash = await db.StoredFiles.Where(f => f.Id == fileId).Select(f => f.Sha256).FirstOrDefaultAsync(ct);
        }
        version.ContentHash = ContentHash.Compute(version.Sections, sourceHash);
        version.Status = next;
        version.SubmittedAt = now;
        document.Status = next;

        // Les remarques du tour précédent sont traitées par cette nouvelle soumission.
        var openRemarks = await db.ReviewComments
            .Where(c => c.DocumentId == documentId && c.Kind == CommentKind.Review && c.ResolvedAt == null).ToListAsync(ct);
        foreach (var remark in openRemarks) remark.ResolvedAt = now;

        db.WorkflowSteps.Add(new WorkflowStep
        {
            DocumentId = document.Id, VersionId = version.Id, Stage = WorkflowStage.Submission,
            AssigneeId = user.Id, ActorId = user.Id, StartedAt = now, CompletedAt = now, Decision = WorkflowDecision.Submitted,
        });

        var manager = await LineValidatorForAsync(version.AuthorId, document.DepartmentId, ct);
        var step = await OpenStepAsync(document, version, WorkflowStage.LineValidation, manager, now, ct);
        await NotifyStepAsync(document, version, step, $"Soumis par {user.Name}.", ct);

        audit.Add(AuditActions.WorkflowTransition,
            $"Soumission de « {document.Title} » v{version.Number} pour validation", nameof(Document), document.Id,
            new { from = from.ToString(), to = next.ToString(), assignee = step.AssigneeId });
        await db.SaveChangesAsync(ct);
        return OperationResult<Document>.Success(document);
    }

    // ------------------------------------------------------------------ Étape en cours et droits

    public sealed record StepContext(Document Document, DocumentVersion Version, WorkflowStep Step, bool CanAct, string? OnBehalfOfId,
        string? Reason);

    /// <summary>Étape ouverte du document et droit de l'utilisateur à décider (assigné, rôle, délégation).</summary>
    public async Task<StepContext?> CurrentStepAsync(int documentId, CancellationToken ct = default)
    {
        var step = await db.WorkflowSteps.Include(s => s.Version).Include(s => s.Document)
            .Where(s => s.DocumentId == documentId && s.CompletedAt == null && s.Stage != WorkflowStage.Submission)
            .OrderByDescending(s => s.StartedAt).FirstOrDefaultAsync(ct);
        if (step is null) return null;

        var (canAct, onBehalfOf, reason) = await CanActAsync(step, step.Version!, ct);
        return new StepContext(step.Document!, step.Version!, step, canAct, onBehalfOf, reason);
    }

    private async Task<(bool CanAct, string? OnBehalfOf, string? Reason)> CanActAsync(WorkflowStep step, DocumentVersion version,
        CancellationToken ct)
    {
        if (!user.IsAuthenticated) return (false, null, null);
        if (version.AuthorId == user.Id)
            return (false, null, "Vous êtes le rédacteur de cette version : elle doit être validée par quelqu'un d'autre.");
        if (step.AssigneeId == user.Id) return (true, step.OnBehalfOfId, null);

        if (step.AssigneeId is null && user.Is(RoleOf(step.Stage))) return (true, null, null);

        if (step.AssigneeId is not null)
        {
            var now = DateTime.UtcNow;
            var delegated = await db.Delegations.AnyAsync(d => d.FromUserId == step.AssigneeId && d.ToUserId == user.Id
                && d.RevokedAt == null && d.StartsAt <= now && d.EndsAt > now && (d.Stage == null || d.Stage == step.Stage), ct);
            if (delegated) return (true, step.AssigneeId, null);
        }

        if (user.Is(Roles.SuperAdmin)) return (true, step.AssigneeId, null);
        return (false, null, null);
    }

    /// <summary>Ouverture de la validation par le valideur : « Soumis » devient « Validation hiérarchique ».</summary>
    public async Task MarkOpenedAsync(StepContext context, CancellationToken ct = default)
    {
        if (!context.CanAct || context.Version.Status != DocumentStatus.Submitted) return;
        var next = DocumentWorkflow.Apply(context.Version.Status, WorkflowAction.StartLineValidation);
        context.Version.Status = next;
        context.Document.Status = next;
        audit.Add(AuditActions.WorkflowTransition, $"Validation hiérarchique ouverte : « {context.Document.Title} » v{context.Version.Number}",
            nameof(Document), context.Document.Id);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Points de checklist HSSE applicables au type du document.</summary>
    public async Task<IReadOnlyList<HsseChecklistItem>> ChecklistAsync(int documentTypeId, CancellationToken ct = default) =>
        await db.HsseChecklistItems.AsNoTracking()
            .Where(i => i.IsActive && (i.DocumentTypeId == null || i.DocumentTypeId == documentTypeId))
            .OrderBy(i => i.SortOrder).ToListAsync(ct);

    // ------------------------------------------------------------------ Décisions

    public async Task<OperationResult<Document>> DecideAsync(int documentId, DecisionRequest request, CancellationToken ct = default)
    {
        var context = await CurrentStepAsync(documentId, ct);
        if (context is null) return OperationResult<Document>.Fail("Aucune étape de validation n'est en cours pour ce document.");
        if (!context.CanAct) return OperationResult<Document>.Denied(context.Reason ?? "Cette étape ne vous est pas attribuée.");
        if (request.Action is not (WorkflowAction.Approve or WorkflowAction.RequestChanges or WorkflowAction.Reject))
            return OperationResult<Document>.Fail("Décision inconnue.");

        var (document, version, step) = (context.Document, context.Version, context.Step);
        var comment = request.Comment?.Trim();
        if (DocumentWorkflow.RequiresComment(request.Action) && (comment is null || comment.Length < 5))
            return OperationResult<Document>.Fail("Un commentaire est obligatoire pour demander des modifications ou rejeter (5 caractères minimum).");
        if (comment is { Length: > 4000 }) return OperationResult<Document>.Fail("Commentaire trop long (4 000 caractères maximum).");

        // Checklist HSSE : tous les points obligatoires doivent être cochés pour valider.
        if (step.Stage == WorkflowStage.HsseReview)
        {
            var items = await ChecklistAsync(document.DocumentTypeId, ct);
            var missing = items.Where(i => i.IsRequired && !request.Checked.Contains(i.Id)).Select(i => i.Label).ToList();
            if (request.Action == WorkflowAction.Approve && missing.Count > 0)
                return OperationResult<Document>.Fail($"Checklist HSSE incomplète : {string.Join(", ", missing)}.");
            foreach (var item in items)
            {
                step.ChecklistResults.Add(new HsseChecklistResult
                {
                    ItemId = item.Id,
                    Checked = request.Checked.Contains(item.Id),
                    Note = request.Notes.TryGetValue(item.Id, out var note) && !string.IsNullOrWhiteSpace(note) ? note.Trim() : null,
                });
            }
        }

        var from = version.Status;
        DocumentStatus next;
        try
        {
            next = DocumentWorkflow.Apply(from, request.Action);
        }
        catch (WorkflowException e)
        {
            return OperationResult<Document>.Fail(e.Message);
        }

        var now = DateTime.UtcNow;
        step.ActorId = user.Id;
        step.OnBehalfOfId = context.OnBehalfOfId;
        step.CompletedAt = now;
        step.Comment = string.IsNullOrEmpty(comment) ? null : comment;
        step.Decision = request.Action switch
        {
            WorkflowAction.Approve => WorkflowDecision.Approved,
            WorkflowAction.RequestChanges => WorkflowDecision.ChangesRequested,
            _ => WorkflowDecision.Rejected,
        };

        if (!string.IsNullOrEmpty(comment))
        {
            db.ReviewComments.Add(new ReviewComment
            {
                DocumentId = document.Id, VersionId = version.Id, Kind = CommentKind.Review, AuthorId = user.Id, Body = comment,
                SectionKey = string.IsNullOrWhiteSpace(request.SectionKey) ? null : request.SectionKey,
            });
        }

        var stageLabel = Labels.Stage(step.Stage);
        var who = user.Name + (context.OnBehalfOfId is null ? "" : " (par délégation)");
        var stakeholders = new[] { version.AuthorId, document.OwnerId };

        switch (request.Action)
        {
            case WorkflowAction.Approve when next == DocumentStatus.Published:
                await PublishAsync(document, version, now, ct);
                break;

            case WorkflowAction.Approve:
            {
                version.Status = next;
                document.Status = next;
                if (step.Stage == WorkflowStage.LineValidation) version.VerifiedById = user.Id;

                var nextStage = next == DocumentStatus.HsseReview ? WorkflowStage.HsseReview : WorkflowStage.FinalApproval;
                var designated = nextStage == WorkflowStage.HsseReview ? document.HsseReviewerId : document.ApproverId;
                var nextStep = await OpenStepAsync(document, version, nextStage, designated, now, ct);
                await NotifyStepAsync(document, version, nextStep, $"{stageLabel} validée par {who}.", ct);
                await notifications.NotifyAsync(stakeholders, new NotificationService.Message(
                    NotificationType.WorkflowDecision, NotificationSeverity.Success,
                    $"{stageLabel} validée : {document.Title} v{version.Number}",
                    $"Validé par {who}. Étape suivante : {Labels.Stage(nextStage).ToLowerInvariant()}.",
                    $"/documents/{document.Id}?onglet=workflow", Email: false), ct);
                break;
            }

            case WorkflowAction.RequestChanges:
                version.Status = next;
                document.Status = next;
                await notifications.NotifyAsync(stakeholders, new NotificationService.Message(
                    NotificationType.WorkflowDecision, NotificationSeverity.Warning,
                    $"Modifications demandées : {document.Title} v{version.Number}",
                    $"{who} ({stageLabel.ToLowerInvariant()}) : « {Shorten(comment!, 200)} »",
                    $"/documents/{document.Id}/editer"), ct);
                break;

            case WorkflowAction.Reject:
                version.Status = next;
                // Une révision rejetée laisse la version en vigueur applicable.
                document.Status = document.CurrentVersionId is null ? DocumentStatus.Rejected : DocumentStatus.Published;
                await notifications.NotifyAsync(stakeholders, new NotificationService.Message(
                    NotificationType.WorkflowDecision, NotificationSeverity.Danger,
                    $"Document rejeté : {document.Title} v{version.Number}",
                    $"{who} ({stageLabel.ToLowerInvariant()}) : « {Shorten(comment!, 200)} »",
                    $"/documents/{document.Id}?onglet=workflow"), ct);
                break;
        }

        audit.Add(AuditActions.WorkflowTransition,
            $"{stageLabel} : {Labels.Decision(step.Decision!.Value).ToLowerInvariant()} — « {document.Title} » v{version.Number}",
            nameof(Document), document.Id,
            new { from = from.ToString(), to = next.ToString(), onBehalfOf = context.OnBehalfOfId, step = step.Id });
        await db.SaveChangesAsync(ct);
        return OperationResult<Document>.Success(document);
    }

    // ------------------------------------------------------------------ Publication

    private async Task PublishAsync(Document document, DocumentVersion version, DateTime now, CancellationToken ct)
    {
        // L'ancienne version passe en « Obsolète » (consultable avec bandeau), ses campagnes de lecture sont closes.
        if (document.CurrentVersionId is { } previousId && previousId != version.Id)
        {
            var previous = await db.DocumentVersions.FirstAsync(v => v.Id == previousId, ct);
            previous.Status = DocumentStatus.Obsolete;
            previous.ObsoletedAt = now;
            var campaigns = await db.ReadingCampaigns.Where(c => c.VersionId == previousId && c.Status == CampaignStatus.Active).ToListAsync(ct);
            foreach (var campaign in campaigns)
            {
                campaign.Status = CampaignStatus.Closed;
                campaign.ClosedAt = now;
            }
        }

        version.Status = DocumentStatus.Published;
        version.ApprovedById = user.Id;
        version.ApprovedAt = now;
        version.PublishedAt = now;
        version.EffectiveDate = now.Date;

        document.CurrentVersionId = version.Id;
        document.Status = DocumentStatus.Published;
        document.ExpiresAt = now.AddMonths(document.ValidityMonths);
        document.NextReviewAt = document.ExpiresAt.Value.AddMonths(-2);

        db.WorkflowSteps.Add(new WorkflowStep
        {
            DocumentId = document.Id, VersionId = version.Id, Stage = WorkflowStage.Publication,
            ActorId = user.Id, StartedAt = now, CompletedAt = now, Decision = WorkflowDecision.Published,
        });

        await notifications.NotifyAsync([version.AuthorId, document.OwnerId], new NotificationService.Message(
            NotificationType.Publication, NotificationSeverity.Success,
            $"Publié : {document.Title} v{version.Number}",
            $"Approuvé par {user.Name}. Applicable à partir d'aujourd'hui.",
            $"/documents/{document.Id}"), ct);

        // Campagne de lecture : chaque personne concernée reçoit le document à lire et signer (cloche + e-mail).
        var readingCampaign = await reading.LaunchCampaignAsync(document, version, now, ct);

        audit.Add(AuditActions.Published, $"Publication de « {document.Title} » v{version.Number}", nameof(Document), document.Id,
            new { version = version.Number, hash = version.ContentHash, readers = readingCampaign.Signatures.Count, due = readingCampaign.DueAt });
    }

    // ------------------------------------------------------------------ Archivage

    public async Task<OperationResult<Document>> ArchiveAsync(int documentId, CancellationToken ct = default)
    {
        var document = await db.Documents.Include(d => d.Versions).FirstOrDefaultAsync(d => d.Id == documentId, ct);
        if (document is null) return OperationResult<Document>.Fail("Document introuvable.");
        if (!access.CanArchive(document)) return OperationResult<Document>.Denied();
        if (document.Versions.Any(v => DocumentWorkflow.IsInReview(v.Status)))
            return OperationResult<Document>.Fail("Une version est en cours de validation : terminez ou rejetez-la avant d'archiver.");

        var now = DateTime.UtcNow;
        foreach (var version in document.Versions.Where(v => v.Status is DocumentStatus.Published or DocumentStatus.Draft
                     or DocumentStatus.ChangesRequested or DocumentStatus.Rejected))
        {
            version.Status = DocumentStatus.Archived;
        }
        document.Status = DocumentStatus.Archived;
        document.ArchivedAt = now;

        var campaigns = await db.ReadingCampaigns.Where(c => c.DocumentId == documentId && c.Status == CampaignStatus.Active).ToListAsync(ct);
        foreach (var campaign in campaigns)
        {
            campaign.Status = CampaignStatus.Closed;
            campaign.ClosedAt = now;
        }

        audit.Add(AuditActions.WorkflowTransition, $"Archivage de « {document.Title} »", nameof(Document), document.Id);
        await db.SaveChangesAsync(ct);
        return OperationResult<Document>.Success(document);
    }

    // ------------------------------------------------------------------ Aides

    public static string RoleOf(WorkflowStage stage) => stage switch
    {
        WorkflowStage.LineValidation => Roles.LineValidator,
        WorkflowStage.HsseReview => Roles.HsseReviewer,
        WorkflowStage.FinalApproval => Roles.Approver,
        _ => Roles.SuperAdmin,
    };

    /// <summary>Crée l'étape avec son échéance SLA ; un valideur absent est remplacé par son délégué.</summary>
    private async Task<WorkflowStep> OpenStepAsync(Document document, DocumentVersion version, WorkflowStage stage, string? assigneeId,
        DateTime now, CancellationToken ct)
    {
        string? onBehalfOf = null;
        if (assigneeId is not null)
        {
            var delegation = await db.Delegations
                .Where(d => d.FromUserId == assigneeId && d.RevokedAt == null && d.StartsAt <= now && d.EndsAt > now
                            && (d.Stage == null || d.Stage == stage))
                .OrderByDescending(d => d.StartsAt).FirstOrDefaultAsync(ct);
            if (delegation is not null && delegation.ToUserId != version.AuthorId)
            {
                onBehalfOf = assigneeId;
                assigneeId = delegation.ToUserId;
            }
        }

        var slaKey = stage switch
        {
            WorkflowStage.LineValidation => SettingKeys.SlaLineValidationDays,
            WorkflowStage.HsseReview => SettingKeys.SlaHsseReviewDays,
            _ => SettingKeys.SlaFinalApprovalDays,
        };
        var sla = await settings.GetIntAsync(slaKey, stage == WorkflowStage.FinalApproval ? 2 : 3, ct);
        var step = new WorkflowStep
        {
            DocumentId = document.Id, VersionId = version.Id, Stage = stage,
            AssigneeId = assigneeId, OnBehalfOfId = onBehalfOf, StartedAt = now, DueAt = BusinessDays.Add(now, sla),
        };
        db.WorkflowSteps.Add(step);
        return step;
    }

    /// <summary>Prévient la ou les personnes attendues sur l'étape (le pool du rôle si personne n'est désigné).</summary>
    private async Task NotifyStepAsync(Document document, DocumentVersion version, WorkflowStep step, string context, CancellationToken ct)
    {
        IEnumerable<string> recipients;
        if (step.AssigneeId is not null)
        {
            recipients = [step.AssigneeId];
        }
        else
        {
            var roleName = RoleOf(step.Stage);
            recipients = await (from ur in db.UserRoles
                                join r in db.Roles on ur.RoleId equals r.Id
                                where r.Name == roleName && ur.UserId != version.AuthorId
                                select ur.UserId).ToListAsync(ct);
        }

        var due = step.DueAt is { } d ? $" Échéance : {Infrastructure.DakarTime.ShortDay(d)}." : "";
        var delegation = step.OnBehalfOfId is null ? "" : " (par délégation)";
        await notifications.NotifyAsync(recipients, new NotificationService.Message(
            NotificationType.WorkflowTask, NotificationSeverity.Warning,
            $"{Labels.Stage(step.Stage)} à faire{delegation} : {document.Title} v{version.Number}",
            context + due,
            $"/documents/{document.Id}/validation"), ct);
    }

    /// <summary>
    /// Valideur hiérarchique : le supérieur du rédacteur (profil) ; à défaut un valideur du département, puis un approbateur.
    /// </summary>
    private async Task<string> LineValidatorForAsync(string authorId, int departmentId, CancellationToken ct)
    {
        var managerId = await db.Users.Where(u => u.Id == authorId).Select(u => u.ManagerId).FirstOrDefaultAsync(ct);
        if (managerId is not null && managerId != authorId) return managerId;

        var validatorRole = await db.Roles.Where(r => r.Name == Roles.LineValidator).Select(r => r.Id).FirstAsync(ct);
        var validator = await (from u in db.Users
                               join ur in db.UserRoles on u.Id equals ur.UserId
                               where ur.RoleId == validatorRole && u.DepartmentId == departmentId && u.Id != authorId && u.IsActive
                               select u.Id).FirstOrDefaultAsync(ct);
        if (validator is not null) return validator;

        var approverRole = await db.Roles.Where(r => r.Name == Roles.Approver).Select(r => r.Id).FirstAsync(ct);
        return await db.UserRoles.Where(ur => ur.RoleId == approverRole && ur.UserId != authorId).Select(ur => ur.UserId).FirstAsync(ct);
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..max].TrimEnd() + "…";

    private static string TextOf(string html) => string.Join(' ',
        System.Net.WebUtility.HtmlDecode(Tags().Replace(html, " "))
            .Replace('…', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();
}
