using HSSE.Data;
using HSSE.Domain;
using HSSE.Services.Documents;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Controllers;

/// <summary>Recherche globale de la palette Ctrl K (documents visibles par l'utilisateur).</summary>
[Authorize]
public sealed class SearchController(AppDbContext db, DocumentAccess access) : Controller
{
    [HttpGet("/api/recherche")]
    public async Task<IActionResult> Index([FromQuery] string? q, CancellationToken ct)
    {
        var term = (q ?? string.Empty).Trim().ToLower();
        if (term.Length < 2) return Json(Array.Empty<PaletteEntry>());

        var visible = await access.VisibleAsync(db.Documents.AsNoTracking(), ct);
        var results = await visible
            .Where(d => d.Status != DocumentStatus.Archived
                        && (d.Title.ToLower().Contains(term) || d.Code.ToLower().Contains(term) || d.Keywords.ToLower().Contains(term)))
            .OrderByDescending(d => d.Title.ToLower().StartsWith(term))
            .ThenByDescending(d => d.UpdatedAt ?? d.CreatedAt)
            .Take(8)
            .Select(d => new { d.Id, d.Title, d.Code, d.Keywords, Icon = d.DocumentType!.Icon })
            .ToListAsync(ct);

        Response.Headers.CacheControl = "no-store";
        return Json(results.Select(r => new PaletteEntry(r.Title, r.Code, r.Icon, $"/documents/{r.Id}", r.Code + " " + r.Keywords)));
    }
}
