using System.Globalization;
using System.Net;
using HSSE.Data;
using HSSE.Domain;
using HSSE.Infrastructure;
using HSSE.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services.Documents;

/// <summary>Lectures composées pour les écrans documentaires (détail, éditeur, formulaires, comparaison).</summary>
public sealed class DocumentQueries(AppDbContext db, DocumentAccess access, CurrentUser user)
{
    public static readonly string[] Tabs = ["contenu", "versions", "workflow", "signatures", "evidences", "commentaires", "historique"];

    private async Task<Document?> LoadAsync(int id, CancellationToken ct) =>
        await db.Documents
            .Include(d => d.DocumentType).Include(d => d.Department).Include(d => d.Template).ThenInclude(t => t!.Sections)
            .Include(d => d.Versions).ThenInclude(v => v.Sections)
            .Include(d => d.Audiences)
            .AsSplitQuery()
            .FirstOrDefaultAsync(d => d.Id == id, ct);

    /// <summary>Null si le document n'existe pas ou n'est pas visible par l'utilisateur.</summary>
    public async Task<DocumentDetailViewModel?> DetailAsync(int id, string? tab, int? versionNumber, CancellationToken ct = default)
    {
        if (!await access.CanViewAsync(id, ct)) return null;
        var document = await LoadAsync(id, ct);
        if (document is null) return null;

        var stepEntities = await db.WorkflowSteps.AsNoTracking().Where(s => s.DocumentId == id)
            .Include(s => s.Assignee).Include(s => s.Actor).Include(s => s.OnBehalfOf).Include(s => s.Version)
            .Include(s => s.ChecklistResults).ThenInclude(r => r.Item)
            .OrderBy(s => s.StartedAt).ThenBy(s => s.Id).ToListAsync(ct);

        var canViewWorking = access.CanViewWorking(document, stepEntities);
        var current = document.Versions.FirstOrDefault(v => v.Id == document.CurrentVersionId);
        var working = document.Versions.Where(v => DocumentAccess.IsWorking(v.Status)).MaxBy(v => v.Number);
        var latest = document.Versions.MaxBy(v => v.Number);

        // Versions consultables : les publiées / obsolètes pour tous, toutes pour les personnes impliquées.
        var viewable = document.Versions
            .Where(v => canViewWorking || v.PublishedAt is not null)
            .OrderByDescending(v => v.Number).ToList();

        var shown = versionNumber is { } n ? viewable.FirstOrDefault(v => v.Number == n) : null;
        shown ??= canViewWorking ? working ?? current ?? latest : current;

        var userIds = document.Versions.SelectMany(v => new[] { v.AuthorId, v.VerifiedById, v.ApprovedById })
            .Append(document.OwnerId).Append(document.ApproverId).Append(document.HsseReviewerId)
            .Where(x => x is not null).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FirstName + " " + u.LastName, ct);
        string? Name(string? userId) => userId is not null && names.TryGetValue(userId, out var name) ? name : null;

        var fileIds = document.Versions.Where(v => v.SourceFileId != null).Select(v => v.SourceFileId!.Value).ToList();
        var sourceNames = await db.StoredFiles.AsNoTracking().Where(f => fileIds.Contains(f.Id))
            .ToDictionaryAsync(f => f.Id, f => f.OriginalName, ct);

        var required = document.Template?.Sections.Where(s => s.IsRequired).Select(s => s.Key).ToHashSet() ?? [];
        var sections = shown?.Sections.OrderBy(s => s.SortOrder)
            .Select(s => new SectionView(s.Key, s.Title, s.Html, required.Contains(s.Key))).ToList() ?? [];

        var versions = viewable.Select(v => new VersionRow(v.Id, v.Number, v.Status, Name(v.AuthorId) ?? "—", v.CreatedAt,
            v.PublishedAt, v.EffectiveDate, v.ChangeSummary, v.ContentHash, Name(v.VerifiedById), Name(v.ApprovedById),
            v.SourceFileId is { } f && sourceNames.TryGetValue(f, out var fn) ? fn : null, v.SourceFileId)).ToList();

        var steps = (canViewWorking ? stepEntities : stepEntities.Where(s => s.Version!.PublishedAt != null))
            .Select(s => new StepView(s.Id, s.Stage, s.Version!.Number, s.Assignee?.FullName, s.Actor?.FullName, s.OnBehalfOf?.FullName,
                s.StartedAt, s.DueAt, s.CompletedAt, s.Decision, s.Comment,
                s.ChecklistResults.OrderBy(r => r.Item!.SortOrder).Select(r => (r.Item!.Label, r.Checked, r.Note)).ToList()))
            .ToList();

        var comments = await db.ReviewComments.AsNoTracking().Where(c => c.DocumentId == id)
            .Where(c => c.Kind == CommentKind.Discussion || canViewWorking)
            .OrderByDescending(c => c.CreatedAt)
            .Select(c => new { c.Id, Author = c.Author!.FirstName + " " + c.Author.LastName, c.Body, c.CreatedAt, c.Kind, c.SectionKey,
                VersionNumber = c.Version != null ? (int?)c.Version.Number : null })
            .ToListAsync(ct);
        var sectionTitles = document.Template?.Sections.ToDictionary(s => s.Key, s => s.Title) ?? [];

        var campaign = await CampaignAsync(document, current, ct);

        var evidence = await db.Evidences.AsNoTracking().Where(e => e.DocumentId == id)
            .OrderByDescending(e => e.CapturedAt)
            .Select(e => new EvidenceView(e.Id, e.Type, e.Title, e.Description, e.FileId, e.File!.ContentType, e.File.OriginalName,
                e.Latitude, e.Longitude, e.Accuracy, e.CapturedAt, e.Author!.FirstName + " " + e.Author.LastName))
            .ToListAsync(ct);

        var idText = id.ToString(CultureInfo.InvariantCulture);
        var history = await db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == nameof(Document) && a.EntityId == idText)
            .OrderByDescending(a => a.OccurredAt).Take(100)
            .Select(a => new HistoryEntry(a.OccurredAt, a.UserName, a.Action, a.Summary))
            .ToListAsync(ct);

        var links = await db.DocumentLinks.AsNoTracking().Where(l => l.DocumentId == id)
            .Select(l => new { l.LinkedDocument!.Code, l.LinkedDocument.Title, l.LinkedDocument.Id }).ToListAsync(ct);
        var visibleLinks = new List<(string, string, int)>();
        foreach (var link in links)
        {
            if (await access.CanViewAsync(link.Id, ct)) visibleLinks.Add((link.Code, link.Title, link.Id));
        }

        var resolvedTab = Tabs.Contains(tab) ? tab! : "contenu";
        var sensitive = document.Classification != Classification.Internal;

        return new DocumentDetailViewModel
        {
            Document = document,
            Tab = resolvedTab,
            Shown = shown,
            Current = current,
            Working = canViewWorking ? working : null,
            Sections = sections,
            Versions = versions,
            Steps = steps,
            Comments = comments.Select(c => new CommentView(c.Id, c.Author, c.Body, c.CreatedAt, c.Kind,
                c.SectionKey is not null && sectionTitles.TryGetValue(c.SectionKey, out var t) ? t : null, c.VersionNumber)).ToList(),
            Campaign = campaign,
            Evidence = evidence,
            History = history,
            Links = visibleLinks,
            AudienceLabels = await AudienceLabelsAsync(document, ct),
            CanViewWorking = canViewWorking,
            CanEdit = access.CanEdit(document, working),
            CanRevise = access.CanRevise(document, working, latest),
            CanArchive = access.CanArchive(document),
            CanSeeSignatures = access.CanSeeSignatureDetails(document),
            IsObsoleteView = shown is not null && shown.Status is DocumentStatus.Obsolete,
            Watermark = sensitive ? $"{user.Name} · {DakarTime.DateTimeText(DateTime.UtcNow)} · {Labels.Classification(document.Classification)}" : null,
            OwnerName = Name(document.OwnerId) ?? "—",
            ApproverName = Name(document.ApproverId),
            HsseReviewerName = Name(document.HsseReviewerId),
        };
    }

    private async Task<CampaignView?> CampaignAsync(Document document, DocumentVersion? current, CancellationToken ct)
    {
        if (current is null) return null;
        var campaign = await db.ReadingCampaigns.AsNoTracking()
            .Where(c => c.DocumentId == document.Id && c.VersionId == current.Id)
            .OrderByDescending(c => c.LaunchedAt).FirstOrDefaultAsync(ct);
        if (campaign is null) return null;

        var rows = await db.ReadSignatures.AsNoTracking().Where(s => s.CampaignId == campaign.Id)
            .Select(s => new
            {
                s.UserId, Name = s.User!.FirstName + " " + s.User.LastName, Department = s.User.Department != null ? s.User.Department.Name : null,
                s.Status, s.SignedAt, s.Method, s.VersionHash, s.ReminderCount, Escalated = s.EscalatedAt != null,
            })
            .ToListAsync(ct);
        var mine = rows.FirstOrDefault(r => r.UserId == user.Id);
        var details = access.CanSeeSignatureDetails(document)
            ? rows.OrderBy(r => r.Status == SignatureStatus.Signed).ThenBy(r => r.Name)
                .Select(r => new SignatureRow(r.Name, r.Department, r.Status, r.SignedAt, r.Method,
                    r.VersionHash == current.ContentHash, r.ReminderCount, r.Escalated)).ToList()
            : [];

        return new CampaignView(campaign.Id, current.Number, campaign.Status, campaign.LaunchedAt, campaign.DueAt, rows.Count,
            rows.Count(r => r.Status == SignatureStatus.Signed), details, mine?.Status, mine?.SignedAt);
    }

    private async Task<IReadOnlyList<string>> AudienceLabelsAsync(Document document, CancellationToken ct)
    {
        var departmentIds = document.Audiences.Where(a => a.DepartmentId != null).Select(a => a.DepartmentId!.Value).ToList();
        var functionIds = document.Audiences.Where(a => a.JobFunctionId != null).Select(a => a.JobFunctionId!.Value).ToList();
        var listIds = document.Audiences.Where(a => a.DistributionListId != null).Select(a => a.DistributionListId!.Value).ToList();
        var userIds = document.Audiences.Where(a => a.UserId != null).Select(a => a.UserId!).ToList();

        var labels = new List<string>();
        labels.AddRange(await db.Departments.AsNoTracking().Where(d => departmentIds.Contains(d.Id)).OrderBy(d => d.Name).Select(d => d.Name).ToListAsync(ct));
        labels.AddRange(await db.JobFunctions.AsNoTracking().Where(f => functionIds.Contains(f.Id)).OrderBy(f => f.Name).Select(f => f.Name).ToListAsync(ct));
        labels.AddRange(await db.DistributionLists.AsNoTracking().Where(l => listIds.Contains(l.Id)).OrderBy(l => l.Name).Select(l => "Liste « " + l.Name + " »").ToListAsync(ct));
        labels.AddRange(await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).Select(u => u.FirstName + " " + u.LastName).ToListAsync(ct));
        return labels;
    }

    // ------------------------------------------------------------------ Création / métadonnées

    public async Task<IReadOnlyList<TemplateCard>> TemplatesAsync(CancellationToken ct = default) =>
        await db.DocumentTemplates.AsNoTracking().Where(t => t.IsActive)
            .OrderBy(t => t.DocumentType!.SortOrder)
            .Select(t => new TemplateCard(t.Id, t.DocumentType!.Code, t.DocumentType.Name, t.DocumentType.Icon, t.Name, t.DocumentType.Description,
                t.Sections.Count, t.DocumentType.DefaultValidityMonths))
            .ToListAsync(ct);

    public async Task<DocumentFormViewModel?> FormAsync(DocumentForm form, int? documentId = null, CancellationToken ct = default)
    {
        var template = (await TemplatesAsync(ct)).FirstOrDefault(t => t.Id == form.TemplateId);
        if (template is null) return null;

        var departments = await db.Departments.AsNoTracking().OrderBy(d => d.Name).Select(d => new { d.Id, d.Name, d.Code }).ToListAsync(ct);
        var functions = await db.JobFunctions.AsNoTracking().OrderBy(f => f.Name).Select(f => new FilterOption(f.Id.ToString(CultureInfo.InvariantCulture), f.Name)).ToListAsync(ct);
        var lists = await db.DistributionLists.AsNoTracking().OrderBy(l => l.Name).Select(l => new FilterOption(l.Id.ToString(CultureInfo.InvariantCulture), l.Name)).ToListAsync(ct);
        var visible = await access.VisibleAsync(db.Documents.AsNoTracking().Where(d => d.CurrentVersionId != null && d.Status != DocumentStatus.Archived), ct);
        var linkable = await visible.Where(d => d.Id != documentId).OrderBy(d => d.Code)
            .Select(d => new FilterOption(d.Id.ToString(CultureInfo.InvariantCulture), d.Code + " · " + d.Title)).ToListAsync(ct);

        string? code = null;
        if (documentId is not null)
        {
            code = await db.Documents.Where(d => d.Id == documentId).Select(d => d.Code).FirstOrDefaultAsync(ct);
        }

        return new DocumentFormViewModel
        {
            Form = form,
            Template = template,
            Departments = departments.Select(d => new FilterOption(d.Id.ToString(CultureInfo.InvariantCulture), d.Name)).ToList(),
            DepartmentCodes = departments.Select(d => (d.Id, d.Code)).ToList(),
            Functions = functions,
            Lists = lists,
            Approvers = await PeopleInRoleAsync(Roles.Approver, ct),
            HsseReviewers = await PeopleInRoleAsync(Roles.HsseReviewer, ct),
            LinkableDocuments = linkable,
            AuthorName = user.Name,
            IsEdit = documentId is not null,
            DocumentId = documentId,
            Code = code,
        };
    }

    public async Task<DocumentForm?> FormFromDocumentAsync(int id, CancellationToken ct = default)
    {
        var d = await db.Documents.AsNoTracking().Include(x => x.Audiences).Include(x => x.Links).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return null;
        var templateId = d.TemplateId ?? await db.DocumentTemplates.Where(t => t.DocumentTypeId == d.DocumentTypeId).Select(t => t.Id).FirstAsync(ct);
        return new DocumentForm
        {
            TemplateId = templateId,
            Title = d.Title,
            DepartmentId = d.DepartmentId,
            Classification = d.Classification,
            ValidityMonths = d.ValidityMonths,
            Keywords = d.Keywords,
            AudienceDepartmentIds = d.Audiences.Where(a => a.DepartmentId != null).Select(a => a.DepartmentId!.Value).ToList(),
            AudienceFunctionIds = d.Audiences.Where(a => a.JobFunctionId != null).Select(a => a.JobFunctionId!.Value).ToList(),
            AudienceListIds = d.Audiences.Where(a => a.DistributionListId != null).Select(a => a.DistributionListId!.Value).ToList(),
            ApproverId = d.ApproverId,
            HsseReviewerId = d.HsseReviewerId,
            LinkedDocumentIds = d.Links.Select(l => l.LinkedDocumentId).ToList(),
        };
    }

    private async Task<IReadOnlyList<PersonOption>> PeopleInRoleAsync(string role, CancellationToken ct) =>
        await (from u in db.Users.AsNoTracking()
               join ur in db.UserRoles on u.Id equals ur.UserId
               join r in db.Roles on ur.RoleId equals r.Id
               where r.Name == role && u.IsActive
               orderby u.LastName
               select new PersonOption(u.Id, u.FirstName + " " + u.LastName, u.JobFunction != null ? u.JobFunction.Name : null))
            .ToListAsync(ct);

    // ------------------------------------------------------------------ Éditeur et comparaison

    public async Task<EditorViewModel?> EditorAsync(int id, CancellationToken ct = default)
    {
        var document = await LoadAsync(id, ct);
        if (document is null) return null;
        var working = document.Versions.Where(v => DocumentAccess.IsWorking(v.Status)).MaxBy(v => v.Number);
        if (!access.CanEdit(document, working)) return null;

        var guidance = document.Template?.Sections.ToDictionary(s => s.Key, s => (s.Guidance, s.IsRequired)) ?? [];
        var reviewComments = await db.ReviewComments.AsNoTracking()
            .Where(c => c.DocumentId == id && c.Kind == CommentKind.Review && c.ResolvedAt == null)
            .OrderByDescending(c => c.CreatedAt)
            .Select(c => new CommentView(c.Id, c.Author!.FirstName + " " + c.Author.LastName, c.Body, c.CreatedAt, c.Kind, c.SectionKey,
                c.Version != null ? (int?)c.Version.Number : null))
            .ToListAsync(ct);
        var source = working!.SourceFileId is { } fileId
            ? await db.StoredFiles.AsNoTracking().Where(f => f.Id == fileId).Select(f => f.OriginalName).FirstOrDefaultAsync(ct)
            : null;

        return new EditorViewModel
        {
            Document = document,
            Version = working,
            Sections = working.Sections.OrderBy(s => s.SortOrder).Select(s => new EditorSection(s.Key, s.Title,
                guidance.TryGetValue(s.Key, out var g) ? g.Guidance : null, s.Html,
                guidance.TryGetValue(s.Key, out var r) && r.IsRequired)).ToList(),
            ChangeSummary = working.ChangeSummary,
            ReviewComments = reviewComments,
            SourceFileName = source,
            SourceFileId = working.SourceFileId,
        };
    }

    public async Task<CompareViewModel?> CompareAsync(int id, int? from, int? to, CancellationToken ct = default)
    {
        var detail = await DetailAsync(id, "versions", null, ct);
        if (detail is null) return null;
        var versions = detail.Versions.OrderBy(v => v.Number).ToList();
        if (versions.Count < 2) return null;

        var toNumber = to ?? versions[^1].Number;
        var fromNumber = from ?? versions.Where(v => v.Number < toNumber).Select(v => v.Number).DefaultIfEmpty(versions[0].Number).Max();
        var allowed = versions.Select(v => v.Number).ToHashSet();
        if (!allowed.Contains(fromNumber) || !allowed.Contains(toNumber)) return null;

        static List<(string, string, string)> Sections(DocumentVersion v) =>
            v.Sections.OrderBy(s => s.SortOrder).Select(s => (s.Key, s.Title, s.Html)).ToList();

        var a = detail.Document.Versions.First(v => v.Number == fromNumber);
        var b = detail.Document.Versions.First(v => v.Number == toNumber);
        return new CompareViewModel
        {
            Document = detail.Document,
            Versions = versions.Select(v => (v.Number, v.Status)).ToList(),
            From = fromNumber,
            To = toNumber,
            Sections = VersionDiff.Compare(Sections(a), Sections(b)),
        };
    }

    /// <summary>Écran de validation : version soumise, checklist, remarques précédentes.</summary>
    public async Task<ValidationViewModel> ValidationAsync(Workflow.WorkflowService.StepContext context,
        IReadOnlyList<HsseChecklistItem> checklist, Workflow.DecisionRequest? posted, string? error, CancellationToken ct = default)
    {
        var document = await db.Documents.AsNoTracking()
            .Include(d => d.DocumentType).Include(d => d.Department).Include(d => d.Template).ThenInclude(t => t!.Sections)
            .FirstAsync(d => d.Id == context.Document.Id, ct);
        var sections = await db.DocumentVersionSections.AsNoTracking().Where(s => s.VersionId == context.Version.Id)
            .OrderBy(s => s.SortOrder).ToListAsync(ct);
        var required = document.Template?.Sections.Where(s => s.IsRequired).Select(s => s.Key).ToHashSet() ?? [];
        var titles = document.Template?.Sections.ToDictionary(s => s.Key, s => s.Title) ?? [];

        var remarks = await db.ReviewComments.AsNoTracking()
            .Where(c => c.DocumentId == document.Id && c.Kind == CommentKind.Review)
            .OrderByDescending(c => c.CreatedAt)
            .Select(c => new { c.Id, Author = c.Author!.FirstName + " " + c.Author.LastName, c.Body, c.CreatedAt, c.Kind, c.SectionKey,
                Number = c.Version != null ? (int?)c.Version.Number : null })
            .Take(20).ToListAsync(ct);

        var names = await db.Users.AsNoTracking()
            .Where(u => u.Id == context.Version.AuthorId || u.Id == context.Step.OnBehalfOfId || u.Id == context.OnBehalfOfId)
            .ToDictionaryAsync(u => u.Id, u => u.FirstName + " " + u.LastName, ct);
        var onBehalf = context.OnBehalfOfId ?? context.Step.OnBehalfOfId;
        var currentNumber = document.CurrentVersionId is { } currentId
            ? await db.DocumentVersions.Where(v => v.Id == currentId).Select(v => (int?)v.Number).FirstOrDefaultAsync(ct)
            : null;

        return new ValidationViewModel
        {
            Document = document,
            Version = context.Version,
            Step = context.Step,
            Sections = sections.Select(s => new SectionView(s.Key, s.Title, s.Html, required.Contains(s.Key))).ToList(),
            Checklist = checklist.Select(i => new ChecklistRow(i.Id, i.Label, i.Description, i.IsRequired,
                posted?.Checked.Contains(i.Id) ?? false, posted?.Notes.GetValueOrDefault(i.Id))).ToList(),
            Remarks = remarks.Select(r => new CommentView(r.Id, r.Author, r.Body, r.CreatedAt, r.Kind,
                r.SectionKey is not null && titles.TryGetValue(r.SectionKey, out var t) ? t : null, r.Number)).ToList(),
            AuthorName = names.GetValueOrDefault(context.Version.AuthorId, "—"),
            OnBehalfOfName = onBehalf is null ? null : names.GetValueOrDefault(onBehalf),
            CurrentVersionNumber = currentNumber == context.Version.Number ? null : currentNumber,
            Comment = posted?.Comment,
            SectionKey = posted?.SectionKey,
            Error = error,
        };
    }

    /// <summary>Filigrane SVG (data URL) répété en fond : nom de l'utilisateur, date, classification.</summary>
    public static string WatermarkDataUrl(string text)
    {
        var encoded = WebUtility.HtmlEncode(text);
        var svg = $"<svg xmlns='http://www.w3.org/2000/svg' width='420' height='240'><text x='20' y='140' transform='rotate(-24 210 120)' " +
                  $"font-family='sans-serif' font-size='15' fill='rgba(62,60,144,0.10)'>{encoded}</text></svg>";
        return "data:image/svg+xml," + Uri.EscapeDataString(svg);
    }
}
