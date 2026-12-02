using System.Linq.Expressions;
using HSSE.Data;
using HSSE.Domain;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services.Documents;

/// <summary>
/// Droits d'accès aux documents : rôle + classification + département (règles centralisées, jamais dans les vues).
/// <list type="bullet">
/// <item>Version publiée « Public interne » : tout le personnel.</item>
/// <item>« Restreint » : membres du département propriétaire et population ciblée.</item>
/// <item>« Confidentiel » : population ciblée explicitement uniquement.</item>
/// <item>Version de travail (brouillon, en revue) : rédacteur, propriétaire, acteurs du circuit, valideurs du rôle de l'étape.</item>
/// <item>Contrôle documentaire, audit et super-admin : tout, en lecture.</item>
/// </list>
/// </summary>
public sealed class DocumentAccess(AppDbContext db, CurrentUser user)
{
    private static readonly DocumentStatus[] WorkingStatuses =
    [
        DocumentStatus.Draft, DocumentStatus.Submitted, DocumentStatus.LineValidation, DocumentStatus.HsseReview,
        DocumentStatus.FinalApproval, DocumentStatus.ChangesRequested,
    ];

    public static bool IsWorking(DocumentStatus status) => WorkingStatuses.Contains(status);

    /// <summary>Filtre les documents que l'utilisateur peut voir (au moins une version).</summary>
    public async Task<IQueryable<Document>> VisibleAsync(IQueryable<Document> query, CancellationToken ct = default)
    {
        if (user.SeesEverything) return query;
        var predicate = await PredicateAsync(ct);
        return query.Where(predicate);
    }

    private async Task<Expression<Func<Document, bool>>> PredicateAsync(CancellationToken ct)
    {
        var userId = user.Id;
        var departmentId = user.DepartmentId ?? -1;
        var lists = (await user.DistributionListIdsAsync(ct)).ToList();
        var functionId = await user.JobFunctionIdAsync(ct) ?? -1;
        var hsse = user.Is(Roles.HsseReviewer);
        var approver = user.Is(Roles.Approver);
        var steps = db.WorkflowSteps;
        // Personnes qui m'ont délégué leurs validations en ce moment : je vois ce qui les attend.
        var now = DateTime.UtcNow;
        var delegators = await db.Delegations
            .Where(x => x.ToUserId == userId && x.RevokedAt == null && x.StartsAt <= now && x.EndsAt > now)
            .Select(x => x.FromUserId).ToListAsync(ct);

        return d =>
            // Personnes impliquées
            d.OwnerId == userId || d.ApproverId == userId || d.HsseReviewerId == userId
            || d.Versions.Any(v => v.AuthorId == userId)
            || steps.Any(s => s.DocumentId == d.Id && (s.AssigneeId == userId || s.ActorId == userId
                                                       || (s.CompletedAt == null && s.AssigneeId != null && delegators.Contains(s.AssigneeId))))
            // Rôles des étapes sans personne désignée
            || (hsse && d.Status == DocumentStatus.HsseReview && d.HsseReviewerId == null)
            || (approver && d.Status == DocumentStatus.FinalApproval && d.ApproverId == null)
            // Version publiée selon la classification
            || (d.CurrentVersionId != null && d.Status != DocumentStatus.Archived && (
                d.Classification == Classification.Internal
                || (d.Classification == Classification.Restricted && d.DepartmentId == departmentId)
                || d.Audiences.Any(a =>
                    (a.Type == AudienceType.Department && a.DepartmentId == departmentId)
                    || (a.Type == AudienceType.User && a.UserId == userId)
                    || (a.Type == AudienceType.JobFunction && a.JobFunctionId == functionId)
                    || (a.Type == AudienceType.DistributionList && a.DistributionListId != null && lists.Contains(a.DistributionListId.Value)))));
    }

    public async Task<bool> CanViewAsync(int documentId, CancellationToken ct = default)
    {
        var query = await VisibleAsync(db.Documents.Where(d => d.Id == documentId), ct);
        return query.Any();
    }

    /// <summary>Peut consulter la version de travail (non publiée) et le circuit détaillé.</summary>
    public bool CanViewWorking(Document document, IEnumerable<WorkflowStep> steps)
    {
        if (user.SeesEverything) return true;
        var id = user.Id;
        if (document.OwnerId == id || document.ApproverId == id || document.HsseReviewerId == id) return true;
        if (document.Versions.Any(v => v.AuthorId == id)) return true;
        if (steps.Any(s => s.AssigneeId == id || s.ActorId == id || s.OnBehalfOfId == id)) return true;
        return (user.Is(Roles.HsseReviewer) && document.Status == DocumentStatus.HsseReview)
               || (user.Is(Roles.Approver) && document.Status == DocumentStatus.FinalApproval);
    }

    /// <summary>Peut modifier le contenu de la version de travail.</summary>
    public bool CanEdit(Document document, DocumentVersion? working)
    {
        if (working is null || !DocumentWorkflow.IsEditable(working.Status) || !user.CanAuthor) return false;
        return working.AuthorId == user.Id || document.OwnerId == user.Id
               || user.Is(Roles.DocumentController) || user.Is(Roles.SuperAdmin);
    }

    /// <summary>Peut ouvrir une nouvelle révision (pas de version de travail en cours).</summary>
    public bool CanRevise(Document document, DocumentVersion? working, DocumentVersion? latest)
    {
        if (working is not null || document.Status == DocumentStatus.Archived || !user.CanAuthor) return false;
        var hasBase = document.CurrentVersionId is not null || latest?.Status == DocumentStatus.Rejected;
        if (!hasBase) return false;
        return document.OwnerId == user.Id
               || user.Is(Roles.DocumentController) || user.Is(Roles.SuperAdmin)
               || (user.Is(Roles.Author) && document.DepartmentId == user.DepartmentId);
    }

    public bool CanArchive(Document document) =>
        document.Status != DocumentStatus.Archived && (user.Is(Roles.DocumentController) || user.Is(Roles.SuperAdmin));

    /// <summary>Liste nominative des signataires : encadrement, propriétaire, contrôle documentaire.</summary>
    public bool CanSeeSignatureDetails(Document document) => user.IsSteering || document.OwnerId == user.Id;

    public CurrentUser User => user;
}
