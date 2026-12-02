using HSSE.Data;
using HSSE.Infrastructure;
using HSSE.Services.Reports;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Controllers;

/// <summary>Tableau de bord de pilotage (encadrement, HSSE, contrôle documentaire, audit, direction).</summary>
[Authorize(Policy = Policies.Steering)]
public sealed class SteeringController(DashboardService dashboard, AppDbContext db) : Controller
{
    [HttpGet("/pilotage")]
    public async Task<IActionResult> Index([FromQuery] string? dept, CancellationToken ct)
    {
        var model = new SteeringViewModel
        {
            Department = dept,
            Departments = await db.Departments.AsNoTracking().OrderBy(d => d.Name).Select(d => new FilterOption(d.Code, d.Name)).ToListAsync(ct),
            Data = await dashboard.BuildAsync(dept, ct),
        };
        // Rafraîchissement automatique (htmx) : seule la zone des indicateurs et graphiques est renvoyée.
        return Request.Headers["HX-Target"] == "dashboard" ? PartialView("_Dashboard", model) : View(model);
    }
}
