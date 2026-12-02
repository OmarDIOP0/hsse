using HSSE.Data;
using HSSE.Domain;
using HSSE.Infrastructure;
using HSSE.Services;
using HSSE.Services.Reports;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Controllers;

/// <summary>Rapports : choix, filtres, aperçu, export PDF et Excel.</summary>
[Authorize(Policy = Policies.Steering)]
public sealed class ReportsController(ReportsService reports, IPdfExportService pdf, AuditService audit, AppDbContext db) : Controller
{
    private const int PreviewRows = 50;

    [HttpGet("/rapports")]
    public async Task<IActionResult> Index([FromQuery] ReportFilter filter, CancellationToken ct)
    {
        var table = await reports.BuildAsync(filter, filter.Type == "audit" ? PreviewRows : null, ct);
        if (table is null && filter.Type == "audit") return Forbid();
        table ??= await reports.BuildAsync(new ReportFilter(), null, ct);

        var total = filter.Type == "audit" ? await reports.CountAsync(filter, ct) : table!.Rows.Count;
        var model = new ReportsViewModel
        {
            Filter = filter,
            Report = table!,
            Total = total,
            PreviewRows = PreviewRows,
            Definitions = ReportsService.Definitions.Where(d => !d.RequiresAudit || reports.CanAudit).ToList(),
            Departments = await db.Departments.AsNoTracking().OrderBy(d => d.Name).Select(d => new FilterOption(d.Code, d.Name)).ToListAsync(ct),
            Types = await db.DocumentTypes.AsNoTracking().OrderBy(t => t.SortOrder).Select(t => new FilterOption(t.Code, t.Name)).ToListAsync(ct),
        };
        return Request.Headers["HX-Target"] == "report" ? PartialView("_Report", model) : View(model);
    }

    [HttpGet("/rapports/export")]
    public async Task<IActionResult> Export([FromQuery] ReportFilter filter, [FromQuery] string format, CancellationToken ct)
    {
        var table = await reports.BuildAsync(filter, null, ct);
        if (table is null) return Forbid();

        var stamp = DakarTime.Now.ToString("yyyyMMdd-HHmm", DakarTime.French);
        var name = $"docuflow-{table.Key}-{stamp}";
        await audit.LogAsync(AuditActions.ReportExported, $"Export {(format == "xlsx" ? "Excel" : "PDF")} : {table.Title} ({table.Rows.Count} lignes)",
            "Report", table.Key, new { filters = table.Filters }, ct);

        return format == "xlsx"
            ? File(ExcelExporter.Export(table), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{name}.xlsx")
            : File(pdf.Report(table), "application/pdf", $"{name}.pdf");
    }
}
