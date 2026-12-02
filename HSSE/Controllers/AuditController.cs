using HSSE.Infrastructure;
using HSSE.Services.Reports;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Controllers;

/// <summary>Journal d'audit immuable : consultation filtrée (export par les rapports).</summary>
[Authorize(Policy = Policies.Audit)]
public sealed class AuditController(ReportsService reports) : Controller
{
    private const int PageSize = 50;

    [HttpGet("/audit")]
    public async Task<IActionResult> Index([FromQuery] ReportFilter filter, [FromQuery] int page = 1, CancellationToken ct = default)
    {
        filter.Type = "audit";
        var query = reports.AuditQuery(filter);
        var total = await query.CountAsync(ct);
        page = Math.Clamp(page, 1, Math.Max(1, (int)Math.Ceiling(total / (double)PageSize)));
        var items = await query.Skip((page - 1) * PageSize).Take(PageSize).ToListAsync(ct);
        var model = new AuditViewModel { Filter = filter, Items = items, Paging = new PageInfo(page, PageSize, total) };
        return Request.Headers["HX-Target"] == "audit-results" ? PartialView("_Results", model) : View(model);
    }
}
