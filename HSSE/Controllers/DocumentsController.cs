using HSSE.Domain;
using HSSE.Infrastructure;
using HSSE.Services;
using HSSE.Services.Documents;
using HSSE.Services.Workflow;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HSSE.Controllers;

[Authorize]
[Route("documents")]
public sealed class DocumentsController(
    LibraryService library,
    DocumentQueries queries,
    DocumentService documents,
    WorkflowService workflow,
    AuditService audit,
    CurrentUser user) : Controller
{
    private bool IsHtmx => Request.Headers.ContainsKey("HX-Request");

    // ------------------------------------------------------------------ Bibliothèque

    [HttpGet("")]
    public async Task<IActionResult> Index([FromQuery] LibraryQuery query, CancellationToken ct)
    {
        var model = await library.SearchAsync(query, user.CanAuthor, ct);
        // htmx : seule la zone de résultats est renvoyée (filtres, tri, pagination sans rechargement).
        return IsHtmx && Request.Headers["HX-Target"] == "results" ? PartialView("_Results", model) : View(model);
    }

    // ------------------------------------------------------------------ Détail

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Show(int id, [FromQuery(Name = "onglet")] string? tab, [FromQuery(Name = "version")] int? version,
        CancellationToken ct)
    {
        var model = await queries.DetailAsync(id, tab, version, ct);
        if (model is null) return NotFound();
        if (await workflow.CurrentStepAsync(id, ct) is { CanAct: true } pending)
        {
            model.PendingDecision = Labels.Stage(pending.Step.Stage);
        }
        if (model.Shown is not null) await audit.LogViewAsync(model.Document, model.Shown.Number, ct);

        if (IsHtmx && Request.Headers["HX-Target"] == "tab-region")
        {
            return PartialView("_Tabs", model);
        }
        return View(model);
    }

    [HttpPost("{id:int}/commentaires")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Comment(int id, [FromForm] string? body, [FromForm] string? sectionKey, CancellationToken ct)
    {
        var result = await documents.AddCommentAsync(id, body, sectionKey, ct);
        if (result.Forbidden) return Forbid();
        if (!result.Ok) TempData["ToastError"] = result.Error;
        else TempData["Toast"] = "Commentaire publié.";
        return RedirectToAction(nameof(Show), new { id, onglet = "commentaires" });
    }

    // ------------------------------------------------------------------ Création

    [HttpGet("nouveau")]
    [Authorize(Policy = Policies.Author)]
    public async Task<IActionResult> New(CancellationToken ct) => View(await queries.TemplatesAsync(ct));

    [HttpGet("nouveau/{templateId:int}")]
    [Authorize(Policy = Policies.Author)]
    public async Task<IActionResult> Create(int templateId, CancellationToken ct)
    {
        var templates = await queries.TemplatesAsync(ct);
        var template = templates.FirstOrDefault(t => t.Id == templateId);
        if (template is null) return NotFound();

        var form = new DocumentForm
        {
            TemplateId = templateId,
            DepartmentId = user.DepartmentId ?? 0,
            ValidityMonths = template.ValidityMonths,
            AudienceDepartmentIds = user.DepartmentId is { } d ? [d] : [],
        };
        var model = await queries.FormAsync(form, ct: ct);
        return model is null ? NotFound() : View("Form", model);
    }

    [HttpPost("nouveau/{templateId:int}")]
    [Authorize(Policy = Policies.Author)]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(21 * 1024 * 1024)]
    public async Task<IActionResult> Create(int templateId, [Bind(Prefix = "Form")] DocumentForm form, CancellationToken ct)
    {
        form.TemplateId = templateId;
        if (form.Mode == "import" && form.SourceFile is null)
        {
            ModelState.AddModelError("Form.SourceFile", "Choisissez le fichier PDF ou Word à importer.");
        }

        if (ModelState.IsValid)
        {
            var result = await documents.CreateAsync(form, ct);
            if (result.Ok)
            {
                TempData["Toast"] = $"Document créé : {result.Value!.Code}";
                return RedirectToAction(nameof(Edit), new { id = result.Value.Id });
            }
            if (result.Forbidden) return Forbid();
            ModelState.AddModelError(string.Empty, result.Error!);
        }

        var model = await queries.FormAsync(form, ct: ct);
        return model is null ? NotFound() : View("Form", model);
    }

    /// <summary>Aperçu de la codification (cartouche en direct de l'assistant) ; ne consomme aucun numéro.</summary>
    [HttpGet("code")]
    [Authorize(Policy = Policies.Author)]
    public async Task<IActionResult> CodePreview([FromQuery] int departmentId, [FromQuery] int templateId, CancellationToken ct) =>
        Content(await documents.PreviewCodeAsync(departmentId, templateId, ct), "text/plain; charset=utf-8");

    // ------------------------------------------------------------------ Métadonnées

    [HttpGet("{id:int}/proprietes")]
    public async Task<IActionResult> Properties(int id, CancellationToken ct)
    {
        var form = await queries.FormFromDocumentAsync(id, ct);
        if (form is null || !await CanEditMetadataAsync(id, ct)) return form is null ? NotFound() : Forbid();
        var model = await queries.FormAsync(form, id, ct);
        return model is null ? NotFound() : View("Form", model);
    }

    [HttpPost("{id:int}/proprietes")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Properties(int id, [Bind(Prefix = "Form")] DocumentForm form, CancellationToken ct)
    {
        var existing = await queries.FormFromDocumentAsync(id, ct);
        if (existing is null) return NotFound();
        form.TemplateId = existing.TemplateId;
        form.DepartmentId = existing.DepartmentId;
        ModelState.Remove("Form.DepartmentId");

        if (ModelState.IsValid)
        {
            var result = await documents.UpdateMetadataAsync(id, form, ct);
            if (result.Forbidden) return Forbid();
            if (result.Ok)
            {
                TempData["Toast"] = "Propriétés enregistrées.";
                return RedirectToAction(nameof(Show), new { id });
            }
            ModelState.AddModelError(string.Empty, result.Error!);
        }
        var model = await queries.FormAsync(form, id, ct);
        return model is null ? NotFound() : View("Form", model);
    }

    private async Task<bool> CanEditMetadataAsync(int id, CancellationToken ct)
    {
        if (user.Is(Roles.DocumentController) || user.Is(Roles.SuperAdmin)) return true;
        return await queries.EditorAsync(id, ct) is not null;
    }

    // ------------------------------------------------------------------ Éditeur

    [HttpGet("{id:int}/editer")]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var model = await queries.EditorAsync(id, ct);
        if (model is null)
        {
            TempData["ToastError"] = "Ce document n'est pas modifiable dans son état actuel.";
            return RedirectToAction(nameof(Show), new { id });
        }
        return View(model);
    }

    [HttpPost("{id:int}/brouillon")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveDraft(int id, [FromBody] SaveDraftRequest request, CancellationToken ct)
    {
        var result = await documents.SaveDraftAsync(id, request, ct);
        if (result.Ok) return Json(new { rowVersion = result.Value.RowVersion, savedAt = result.Value.SavedAt });
        var status = result.Conflict ? StatusCodes.Status409Conflict : result.Forbidden ? StatusCodes.Status403Forbidden : StatusCodes.Status400BadRequest;
        return StatusCode(status, new { error = result.Error });
    }

    [HttpPost("{id:int}/images")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(21 * 1024 * 1024)]
    public async Task<IActionResult> UploadImage(int id, IFormFile? file, CancellationToken ct)
    {
        var result = await documents.UploadImageAsync(id, file, ct);
        if (result.Forbidden) return Forbid();
        return result.Ok ? Json(new { url = $"/fichiers/{result.Value!.Id}" }) : BadRequest(new { error = result.Error });
    }

    [HttpPost("{id:int}/soumettre")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Submit(int id, CancellationToken ct)
    {
        var result = await workflow.SubmitAsync(id, ct);
        if (result.Ok)
        {
            TempData["Toast"] = "Document soumis pour validation.";
            return RedirectToAction(nameof(Show), new { id, onglet = "workflow" });
        }
        TempData["ToastError"] = result.Error;
        return result.Forbidden ? RedirectToAction(nameof(Show), new { id }) : RedirectToAction(nameof(Edit), new { id });
    }

    // ------------------------------------------------------------------ Export PDF

    /// <summary>PDF de la version affichée ; filigrane nominatif pour Restreint / Confidentiel, mention « obsolète » sinon.</summary>
    [HttpGet("{id:int}/pdf")]
    public async Task<IActionResult> Pdf(int id, [FromQuery(Name = "version")] int? version,
        [FromServices] HSSE.Services.Reports.IPdfExportService pdf, [FromServices] HSSE.Services.Files.IFileStorage storage,
        [FromServices] HSSE.Data.AppDbContext db, [FromServices] ISettingsService settings, CancellationToken ct)
    {
        var model = await queries.DetailAsync(id, "contenu", version, ct);
        if (model?.Shown is null) return NotFound();
        var d = model.Document;
        var v = model.Shown;
        var row = model.Versions.First(x => x.Id == v.Id);

        // Images insérées dans le contenu (/fichiers/{id}).
        var imageIds = model.Sections
            .SelectMany(s => System.Text.RegularExpressions.Regex.Matches(s.Html, "/fichiers/([0-9a-fA-F-]{36})").Select(m => Guid.Parse(m.Groups[1].Value)))
            .Distinct().ToList();
        var images = new Dictionary<Guid, byte[]>();
        foreach (var file in await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
                     db.StoredFiles.Where(f => imageIds.Contains(f.Id) && f.ContentType.StartsWith("image/")), ct))
        {
            if (await storage.ReadAsync(file, ct) is { } bytes) images[file.Id] = bytes;
        }

        var bytesPdf = pdf.Document(new HSSE.Services.Reports.DocumentPdfModel
        {
            Organization = await settings.GetStringAsync(SettingKeys.OrganizationName, "DP World Dakar — Terminal à conteneurs", ct),
            Code = d.Code,
            Title = d.Title,
            Type = d.DocumentType!.Name,
            Department = d.Department!.Name,
            Version = v.Number,
            Status = Labels.Status(v.Status),
            Classification = Labels.Classification(d.Classification),
            EffectiveDate = v.EffectiveDate is { } e ? DakarTime.LongDate(e) : null,
            Author = row.AuthorName,
            Verifier = row.VerifiedBy,
            Approver = row.ApprovedBy ?? model.ApproverName,
            Hash = v.ContentHash,
            Sections = model.Sections.Select(s => (s.Title, s.Html)).ToList(),
            History = model.Versions.Where(x => x.PublishedAt is not null).OrderByDescending(x => x.Number)
                .Select(x => (x.Number, DakarTime.LongDate(x.PublishedAt!.Value), x.ChangeSummary, x.AuthorName)).ToList(),
            Watermark = model.Watermark,
            Obsolete = v.Status == DocumentStatus.Obsolete,
            Images = images,
            GeneratedFor = $"{user.Name} le {DakarTime.DateTimeText(DateTime.UtcNow)}",
        });

        await audit.LogAsync(AuditActions.FileDownloaded, $"Export PDF de « {d.Title} » v{v.Number}", nameof(Document), d.Id,
            new { version = v.Number, watermark = model.Watermark is not null }, ct);
        return File(bytesPdf, "application/pdf", $"{d.Code}-v{v.Number}.pdf");
    }

    // ------------------------------------------------------------------ Validation

    [HttpGet("{id:int}/validation")]
    public async Task<IActionResult> Validate(int id, CancellationToken ct)
    {
        var context = await workflow.CurrentStepAsync(id, ct);
        if (context is null || !context.CanAct)
        {
            TempData["ToastError"] = context?.Reason ?? (context is null
                ? "Aucune validation n'est en cours sur ce document."
                : "Cette étape de validation ne vous est pas attribuée.");
            return RedirectToAction(nameof(Show), new { id, onglet = "workflow" });
        }

        await workflow.MarkOpenedAsync(context, ct);
        var checklist = context.Step.Stage == WorkflowStage.HsseReview
            ? await workflow.ChecklistAsync(context.Document.DocumentTypeId, ct) : [];
        await audit.LogViewAsync(context.Document, context.Version.Number, ct);
        return View(await queries.ValidationAsync(context, checklist, null, null, ct));
    }

    [HttpPost("{id:int}/decision")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Decide(int id, DecisionRequest request, CancellationToken ct)
    {
        var result = await workflow.DecideAsync(id, request, ct);
        if (result.Ok)
        {
            TempData["Toast"] = request.Action switch
            {
                WorkflowAction.Approve when result.Value!.Status == DocumentStatus.Published => "Document approuvé et publié.",
                WorkflowAction.Approve => "Validé : le document passe à l'étape suivante.",
                WorkflowAction.RequestChanges => "Modifications demandées : le rédacteur est prévenu.",
                _ => "Document rejeté : le rédacteur est prévenu.",
            };
            return RedirectToAction(nameof(Show), new { id, onglet = "workflow" });
        }
        if (result.Forbidden)
        {
            TempData["ToastError"] = result.Error;
            return RedirectToAction(nameof(Show), new { id, onglet = "workflow" });
        }

        // Erreur de saisie : on réaffiche l'écran avec ce qui avait été saisi.
        var context = await workflow.CurrentStepAsync(id, ct);
        if (context is null) return RedirectToAction(nameof(Show), new { id });
        var checklist = context.Step.Stage == WorkflowStage.HsseReview
            ? await workflow.ChecklistAsync(context.Document.DocumentTypeId, ct) : [];
        Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        return View(nameof(Validate), await queries.ValidationAsync(context, checklist, request, result.Error, ct));
    }

    // ------------------------------------------------------------------ Révisions

    [HttpPost("{id:int}/revision")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Revise(int id, CancellationToken ct)
    {
        var result = await documents.CreateRevisionAsync(id, ct);
        if (result.Forbidden) return Forbid();
        if (!result.Ok)
        {
            TempData["ToastError"] = result.Error;
            return RedirectToAction(nameof(Show), new { id });
        }
        TempData["Toast"] = $"Révision v{result.Value!.Number} ouverte : la version en vigueur reste applicable jusqu'à la publication.";
        return RedirectToAction(nameof(Edit), new { id });
    }

    [HttpGet("{id:int}/comparer")]
    public async Task<IActionResult> Compare(int id, [FromQuery(Name = "de")] int? from, [FromQuery(Name = "a")] int? to, CancellationToken ct)
    {
        var model = await queries.CompareAsync(id, from, to, ct);
        if (model is null)
        {
            TempData["ToastError"] = "Il faut au moins deux versions consultables pour comparer.";
            return RedirectToAction(nameof(Show), new { id, onglet = "versions" });
        }
        return View(model);
    }

    [HttpPost("{id:int}/archiver")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Archive(int id, CancellationToken ct)
    {
        var result = await workflow.ArchiveAsync(id, ct);
        if (result.Forbidden) return Forbid();
        if (result.Ok) TempData["Toast"] = "Document archivé.";
        else TempData["ToastError"] = result.Error;
        return RedirectToAction(nameof(Show), new { id });
    }
}
