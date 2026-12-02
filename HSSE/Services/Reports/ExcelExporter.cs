using ClosedXML.Excel;
using HSSE.Infrastructure;

namespace HSSE.Services.Reports;

/// <summary>Export Excel d'un rapport : en-tête aux couleurs DP World, filtres appliqués, tableau filtrable, volets figés.</summary>
public static class ExcelExporter
{
    private static readonly XLColor Indigo = XLColor.FromHtml("#3E3C90");
    private static readonly XLColor Tint = XLColor.FromHtml("#ECECFF");
    private static readonly XLColor Alert = XLColor.FromHtml("#C00000");

    public static byte[] Export(ReportTable report)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(SheetName(report.Title));
        var columns = report.Columns.Count;

        sheet.Cell(1, 1).Value = report.Organization;
        sheet.Range(1, 1, 1, columns).Merge().Style.Font.SetBold().Font.SetFontColor(XLColor.White).Fill.SetBackgroundColor(Indigo);
        sheet.Cell(2, 1).Value = report.Title;
        sheet.Range(2, 1, 2, columns).Merge().Style.Font.SetBold().Font.SetFontSize(16);
        sheet.Cell(3, 1).Value = $"Généré le {DakarTime.DateTimeText(report.GeneratedAt)} par {report.GeneratedBy} — DocuFlow";
        sheet.Range(3, 1, 3, columns).Merge().Style.Font.SetFontColor(XLColor.FromHtml("#6E6E72"));
        sheet.Cell(4, 1).Value = report.Filters.Count == 0 ? "Filtres : aucun" : "Filtres : " + string.Join(" · ", report.Filters);
        sheet.Range(4, 1, 4, columns).Merge().Style.Font.SetItalic();

        const int headerRow = 6;
        for (var c = 0; c < columns; c++)
        {
            var cell = sheet.Cell(headerRow, c + 1);
            cell.Value = report.Columns[c].Title;
            cell.Style.Font.SetBold().Font.SetFontColor(Indigo).Fill.SetBackgroundColor(Tint);
        }

        for (var r = 0; r < report.Rows.Count; r++)
        {
            var row = report.Rows[r];
            for (var c = 0; c < columns; c++)
            {
                var cell = sheet.Cell(headerRow + 1 + r, c + 1);
                var value = c < row.Length ? row[c] : "";
                // Valeurs numériques gardées en nombre (tri et calculs dans Excel).
                if (report.Columns[c].Numeric && decimal.TryParse(value.Replace(" ", "").Replace(" ", "").Replace("%", "").Replace("j", "").Trim(),
                        System.Globalization.NumberStyles.Number, DakarTime.French, out var number))
                {
                    cell.Value = value.Contains('%') ? number / 100 : number;
                    if (value.Contains('%')) cell.Style.NumberFormat.Format = "0 %";
                }
                else
                {
                    cell.Value = value;
                }
                if (report.AlertRows.Contains(r)) cell.Style.Font.SetFontColor(Alert);
            }
        }

        var lastRow = headerRow + Math.Max(1, report.Rows.Count);
        var table = sheet.Range(headerRow, 1, lastRow, columns);
        table.SetAutoFilter();
        table.Style.Border.SetOutsideBorder(XLBorderStyleValues.Thin).Border.SetInsideBorder(XLBorderStyleValues.Hair);
        sheet.SheetView.FreezeRows(headerRow);
        sheet.Columns(1, columns).AdjustToContents(headerRow, lastRow, 8, 60);
        sheet.Style.Alignment.SetVertical(XLAlignmentVerticalValues.Top);

        sheet.Cell(lastRow + 2, 1).Value = $"{report.Rows.Count} ligne(s).";
        sheet.Cell(lastRow + 2, 1).Style.Font.SetItalic();

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static string SheetName(string title)
    {
        var invalid = new[] { ':', '\\', '/', '?', '*', '[', ']' };
        var name = new string(title.Where(c => !invalid.Contains(c)).ToArray());
        return name.Length > 31 ? name[..31] : name;
    }
}
