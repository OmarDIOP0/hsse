using HSSE.Data;
using HSSE.Infrastructure;
using HSSE.Services.Admin;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Areas.Admin.Controllers;

/// <summary>Comptes utilisateurs et attribution des rôles (Super-admin).</summary>
[Area("Admin")]
[Authorize(Policy = Policies.Administration)]
[Route("admin/utilisateurs")]
public sealed class UsersController(UserAdminService accounts, AppDbContext db) : Controller
{
    private const int PageSize = 25;
    private const string PasswordKey = "TempPassword";

    [HttpGet("")]
    public async Task<IActionResult> Index([FromQuery] UserAdminQuery query, [FromQuery] int page = 1, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        var (items, total) = await accounts.ListAsync(query, page, PageSize, ct);
        var pages = Math.Max(1, (int)Math.Ceiling(total / (double)PageSize));
        if (page > pages)
        {
            page = pages;
            (items, total) = await accounts.ListAsync(query, page, PageSize, ct);
        }

        var model = new UsersViewModel
        {
            Query = query,
            Items = items,
            Paging = new PageInfo(page, PageSize, total),
            Counts = await accounts.CountsAsync(ct),
            Departments = await db.Departments.AsNoTracking().OrderBy(d => d.Name)
                .Select(d => new FilterOption(d.Id.ToString(), d.Name)).ToListAsync(ct),
        };
        return Request.Headers["HX-Target"] == "users-results" ? PartialView("_Results", model) : View(model);
    }

    [HttpGet("nouveau")]
    public async Task<IActionResult> New(CancellationToken ct) => View("Form", await accounts.NewAsync(ct));

    [HttpPost("nouveau")]
    public async Task<IActionResult> Create([Bind(Prefix = "Form")] UserForm form, CancellationToken ct)
    {
        if (ModelState.IsValid)
        {
            var result = await accounts.CreateAsync(form, ct);
            if (result.Ok)
            {
                TempData[PasswordKey] = result.Value.Password;
                TempData["Toast"] = "Compte créé.";
                return Redirect($"/admin/utilisateurs/{result.Value.Id}");
            }
            ModelState.AddModelError(string.Empty, result.Error!);
        }
        return View("Form", await accounts.RebuildAsync(null, form, ct));
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> Edit(string id, CancellationToken ct)
    {
        var model = await accounts.GetAsync(id, ct);
        if (model is null) return NotFound();
        model.TemporaryPassword = TempData[PasswordKey] as string;
        // Mot de passe provisoire affiché une seule fois : jamais mis en cache.
        if (model.TemporaryPassword is not null) Response.Headers.CacheControl = "no-store";
        return View("Form", model);
    }

    [HttpPost("{id}")]
    public async Task<IActionResult> Update(string id, [Bind(Prefix = "Form")] UserForm form, CancellationToken ct)
    {
        if (ModelState.IsValid)
        {
            var result = await accounts.UpdateAsync(id, form, ct);
            if (result.Ok)
            {
                TempData["Toast"] = "Compte mis à jour. Les nouveaux droits s'appliquent dans la minute.";
                return Redirect($"/admin/utilisateurs/{id}");
            }
            ModelState.AddModelError(string.Empty, result.Error!);
        }
        var model = await accounts.RebuildAsync(id, form, ct);
        return model.Id is null ? NotFound() : View("Form", model);
    }

    [HttpPost("{id}/deverrouiller")]
    public async Task<IActionResult> Unlock(string id, CancellationToken ct)
    {
        var result = await accounts.UnlockAsync(id, ct);
        if (result.Ok) TempData["Toast"] = "Compte déverrouillé.";
        else TempData["ToastError"] = result.Error;
        return Redirect($"/admin/utilisateurs/{id}");
    }

    [HttpPost("{id}/mot-de-passe")]
    public async Task<IActionResult> ResetPassword(string id, CancellationToken ct)
    {
        var result = await accounts.ResetPasswordAsync(id, ct);
        if (result.Ok) TempData[PasswordKey] = result.Value;
        else TempData["ToastError"] = result.Error;
        return Redirect($"/admin/utilisateurs/{id}");
    }
}
