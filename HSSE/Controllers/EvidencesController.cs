using HSSE.Data;
using HSSE.Domain;
using HSSE.Services;
using HSSE.Services.Documents;
using HSSE.Services.Evidences;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Controllers;

/// <summary>Évidences terrain : galerie, ajout (y compris rejoué depuis la file hors ligne), fiche, retrait.</summary>
[Authorize]
public sealed class EvidencesController(EvidenceService evidence, AppDbContext db, DocumentAccess access) : Controller
{
    [HttpGet("/evidences")]
    public async Task<IActionResult> Index([FromQuery] EvidenceFilter filter, CancellationToken ct)
    {
        var (items, paging, counts) = await evidence.SearchAsync(filter, ct);
        var model = new EvidenceGalleryViewModel
        {
            Filter = filter,
            Items = items,
            Paging = paging,
            Counts = counts,
            Departments = await db.Departments.AsNoTracking().OrderBy(d => d.Name).Select(d => new FilterOption(d.Code, d.Name)).ToListAsync(ct),
            DocumentTitle = filter.Document is { } id ? await db.Documents.Where(d => d.Id == id).Select(d => d.Title).FirstOrDefaultAsync(ct) : null,
        };
        return Request.Headers["HX-Target"] == "gallery" ? PartialView("_Gallery", model) : View(model);
    }

    [HttpGet("/evidences/nouvelle")]
    public async Task<IActionResult> New([FromQuery(Name = "document")] int? documentId, CancellationToken ct)
    {
        var visible = await access.VisibleAsync(db.Documents.AsNoTracking()
            .Where(d => d.CurrentVersionId != null && d.Status != DocumentStatus.Archived), ct);
        var documents = await visible.OrderBy(d => d.Code)
            .Select(d => new FilterOption(d.Id.ToString(), d.Code + " · " + d.Title)).ToListAsync(ct);
        return View(new EvidenceFormViewModel { Documents = documents, DocumentId = documentId });
    }

    /// <summary>Réception d'une évidence (formulaire en ligne ou file hors ligne). Idempotent grâce à ClientId.</summary>
    [HttpPost("/api/evidences")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(21 * 1024 * 1024)]
    public async Task<IActionResult> Create([FromForm] EvidenceUpload upload, CancellationToken ct)
    {
        var result = await evidence.CreateAsync(upload, ct);
        if (!result.Ok) return BadRequest(new { error = result.Error });
        return Json(new { id = result.Value!.Id, duplicate = result.Value.Duplicate, url = $"/evidences?ouvrir={result.Value.Id}" });
    }

    /// <summary>Fiche d'une évidence (contenu de la fenêtre de la galerie).</summary>
    [HttpGet("/evidences/{id:int}")]
    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var card = await evidence.GetAsync(id, ct);
        if (card is null) return NotFound();
        ViewData["CanDelete"] = evidence.CanDelete(card.AuthorId);
        return PartialView("_Detail", card);
    }

    [HttpPost("/evidences/{id:int}/supprimer")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var result = await evidence.DeleteAsync(id, ct);
        if (result.Forbidden) return Forbid();
        if (result.Ok) TempData["Toast"] = "Évidence retirée.";
        else TempData["ToastError"] = result.Error;
        return Redirect("/evidences");
    }
}
