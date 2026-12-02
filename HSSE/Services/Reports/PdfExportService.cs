using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using HSSE.Infrastructure;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using IElement = AngleSharp.Dom.IElement;

namespace HSSE.Services.Reports;

/// <summary>Document à exporter en PDF (contenu déjà nettoyé, sections dans l'ordre).</summary>
public sealed class DocumentPdfModel
{
    public required string Organization { get; init; }
    public required string Code { get; init; }
    public required string Title { get; init; }
    public required string Type { get; init; }
    public required string Department { get; init; }
    public required int Version { get; init; }
    public required string Status { get; init; }
    public required string Classification { get; init; }
    public string? EffectiveDate { get; init; }
    public string? Author { get; init; }
    public string? Verifier { get; init; }
    public string? Approver { get; init; }
    public string? Hash { get; init; }
    public required IReadOnlyList<(string Title, string Html)> Sections { get; init; }
    public required IReadOnlyList<(int Number, string Date, string Change, string Author)> History { get; init; }

    /// <summary>Filigrane (nom, date, classification) pour les documents Restreint et Confidentiel.</summary>
    public string? Watermark { get; init; }

    public bool Obsolete { get; init; }

    /// <summary>Images insérées (/fichiers/{id}) déjà lues depuis le stockage.</summary>
    public IReadOnlyDictionary<Guid, byte[]> Images { get; init; } = new Dictionary<Guid, byte[]>();

    public required string GeneratedFor { get; init; }
}

/// <summary>
/// Exports PDF. Implémentation QuestPDF : la licence Community gratuite est réservée aux petites structures
/// (démonstration) ; une licence commerciale ou une autre implémentation de cette interface sera nécessaire en production DP World.
/// </summary>
public interface IPdfExportService
{
    byte[] Report(ReportTable report);
    byte[] Document(DocumentPdfModel document);
}

public sealed class QuestPdfExportService : IPdfExportService
{
    private static readonly string Indigo = "#3E3C90";
    private static readonly string Ink = "#1C1825";
    private static readonly string Muted = "#6E6E72";
    private static readonly string Line = "#D5D5DD";
    private static readonly string Tint = "#ECECFF";

    // ------------------------------------------------------------------ Rapports

    public byte[] Report(ReportTable report) => QuestPDF.Fluent.Document.Create(container =>
    {
        container.Page(page =>
        {
            page.Size(PageSizes.A4.Landscape());
            page.Margin(28);
            page.DefaultTextStyle(x => x.FontSize(8.5f).FontColor(Ink));
            page.Header().Element(c => Header(c, report.Organization, report.Title,
                $"Généré le {DakarTime.DateTimeText(report.GeneratedAt)} par {report.GeneratedBy}",
                report.Filters.Count == 0 ? "Filtres : aucun" : "Filtres : " + string.Join(" · ", report.Filters)));
            page.Content().PaddingTop(10).Element(c => ReportTableBody(c, report));
            page.Footer().Element(c => Footer(c, "DocuFlow — document de travail interne"));
        });
    }).GeneratePdf();

    private static void ReportTableBody(IContainer container, ReportTable report)
    {
        if (report.Rows.Count == 0)
        {
            container.PaddingVertical(40).AlignCenter().Text("Aucune donnée pour ces filtres.").FontColor(Muted).FontSize(11);
            return;
        }

        container.Column(column =>
        {
            column.Item().Table(table =>
            {
                table.ColumnsDefinition(cols =>
                {
                    foreach (var c in report.Columns) cols.RelativeColumn((float)c.Width);
                });
                table.Header(header =>
                {
                    foreach (var c in report.Columns)
                    {
                        header.Cell().Background(Tint).BorderBottom(1).BorderColor(Indigo).Padding(4)
                            .AlignLeft().Text(c.Title).Bold().FontColor(Indigo).FontSize(8);
                    }
                });
                for (var r = 0; r < report.Rows.Count; r++)
                {
                    var row = report.Rows[r];
                    var alert = report.AlertRows.Contains(r);
                    for (var c = 0; c < report.Columns.Count; c++)
                    {
                        var cell = table.Cell().BorderBottom(0.5f).BorderColor(Line).Background(r % 2 == 1 ? "#FAFAFC" : Colors.White).Padding(4);
                        var text = (report.Columns[c].Numeric ? cell.AlignRight() : cell.AlignLeft()).Text(c < row.Length ? row[c] : "");
                        if (alert) text.FontColor("#C00000");
                    }
                }
            });
            column.Item().PaddingTop(6).Text($"{report.Rows.Count} ligne(s). Les lignes en rouge signalent un retard ou une expiration.")
                .FontColor(Muted).FontSize(7.5f);
        });
    }

    // ------------------------------------------------------------------ Document

    public byte[] Document(DocumentPdfModel model) => QuestPDF.Fluent.Document.Create(container =>
    {
        container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(36);
            page.DefaultTextStyle(x => x.FontSize(10).FontColor(Ink).LineHeight(1.35f));

            if (model.Watermark is not null || model.Obsolete)
            {
                page.Foreground().Element(c => Watermark(c, model.Obsolete ? "VERSION OBSOLÈTE" : model.Watermark!, model.Obsolete));
            }

            page.Header().Element(c => Header(c, model.Organization, $"{model.Code} · v{model.Version}", model.Title,
                $"{model.Classification} · {model.Status}"));
            page.Content().PaddingTop(12).Column(column =>
            {
                column.Spacing(14);
                column.Item().Element(c => Cartouche(c, model));
                var number = 2;
                foreach (var (title, html) in model.Sections)
                {
                    if (string.IsNullOrWhiteSpace(html)) { number++; continue; }
                    var n = number++;
                    column.Item().Column(section =>
                    {
                        section.Spacing(6);
                        section.Item().Text($"{n}. {title}").Bold().FontSize(13).FontColor(Indigo);
                        section.Item().Element(c => HtmlBlocks(c, html, model.Images));
                    });
                }
                column.Item().Column(history =>
                {
                    history.Spacing(6);
                    history.Item().Text($"{number}. Historique des révisions").Bold().FontSize(13).FontColor(Indigo);
                    history.Item().Table(table =>
                    {
                        table.ColumnsDefinition(c => { c.ConstantColumn(50); c.ConstantColumn(80); c.RelativeColumn(3); c.RelativeColumn(1.4f); });
                        table.Header(h =>
                        {
                            foreach (var label in new[] { "Version", "Date", "Nature des changements", "Rédacteur" })
                                h.Cell().Background(Tint).Padding(4).Text(label).Bold().FontColor(Indigo).FontSize(8.5f);
                        });
                        foreach (var row in model.History)
                        {
                            foreach (var value in new[] { $"v{row.Number}", row.Date, row.Change, row.Author })
                                table.Cell().BorderBottom(0.5f).BorderColor(Line).Padding(4).Text(value).FontSize(8.5f);
                        }
                    });
                });
                if (model.Hash is not null)
                {
                    column.Item().Text($"Empreinte SHA-256 de la version : {model.Hash}").FontSize(7).FontColor(Muted);
                }
            });
            page.Footer().Element(c => Footer(c, $"Exporté pour {model.GeneratedFor} — seule la version en ligne dans DocuFlow fait foi."));
        });
    }).GeneratePdf();

    private static void Cartouche(IContainer container, DocumentPdfModel m)
    {
        container.Border(0.8f).BorderColor(Line).Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(); c.RelativeColumn(); c.RelativeColumn(); c.RelativeColumn(); });
            void Cell(string label, string? value, uint span = 1) =>
                table.Cell().ColumnSpan(span).BorderBottom(0.5f).BorderRight(0.5f).BorderColor(Line).Padding(6).Column(col =>
                {
                    col.Item().Text(label.ToUpperInvariant()).FontSize(6.5f).Bold().FontColor(Muted);
                    col.Item().Text(string.IsNullOrEmpty(value) ? "—" : value).FontSize(9).SemiBold();
                });
            Cell("Titre", m.Title, 4);
            Cell("Codification", m.Code);
            Cell("Type", m.Type);
            Cell("Département", m.Department);
            Cell("Version", $"v{m.Version} · {m.Status}");
            Cell("Date d'application", m.EffectiveDate);
            Cell("Rédacteur", m.Author);
            Cell("Vérificateur", m.Verifier);
            Cell("Approbateur", m.Approver);
            Cell("Classification", m.Classification, 4);
        });
    }

    /// <summary>Rendu du HTML nettoyé de l'éditeur (paragraphes, titres, listes, tableaux, encadrés, images).</summary>
    private static void HtmlBlocks(IContainer container, string html, IReadOnlyDictionary<Guid, byte[]> images)
    {
        var document = new HtmlParser().ParseDocument($"<body>{html}</body>");
        container.Column(column =>
        {
            column.Spacing(5);
            foreach (var node in document.Body!.ChildNodes) Block(column, node, images, 0);
        });
    }

    private static void Block(ColumnDescriptor column, INode node, IReadOnlyDictionary<Guid, byte[]> images, int depth)
    {
        if (node is IText text)
        {
            if (!string.IsNullOrWhiteSpace(text.Data)) column.Item().Text(text.Data.Trim());
            return;
        }
        if (node is not IElement element) return;

        switch (element.LocalName)
        {
            case "p":
                column.Item().Text(t => Inline(t, element));
                break;
            case "h3":
                column.Item().PaddingTop(4).Text(t => Inline(t, element, bold: true, size: 11.5f));
                break;
            case "h4":
                column.Item().PaddingTop(2).Text(t => Inline(t, element, bold: true, size: 10.5f));
                break;
            case "ul":
            case "ol":
                var index = 1;
                foreach (var li in element.Children.Where(c => c.LocalName == "li"))
                {
                    var marker = element.LocalName == "ol" ? $"{index++}." : "•";
                    column.Item().PaddingLeft(depth * 12).Row(row =>
                    {
                        row.ConstantItem(16).Text(marker).FontColor(Indigo);
                        row.RelativeItem().Column(inner =>
                        {
                            inner.Spacing(3);
                            var hasBlocks = li.Children.Any(c => c.LocalName is "p" or "ul" or "ol");
                            if (hasBlocks) foreach (var child in li.ChildNodes) Block(inner, child, images, depth + 1);
                            else inner.Item().Text(t => Inline(t, li));
                        });
                    });
                }
                break;
            case "blockquote":
                column.Item().BorderLeft(2).BorderColor(Indigo).PaddingLeft(8).Column(inner =>
                {
                    foreach (var child in element.ChildNodes) Block(inner, child, images, depth);
                });
                break;
            case "div" when element.ClassList.Contains("doc-callout"):
                var (border, background) = element.ClassList.Contains("doc-callout--danger") ? ("#E70000", "#FDECEC")
                    : element.ClassList.Contains("doc-callout--warning") ? ("#D97706", "#FDF3E3") : (Indigo, Tint);
                column.Item().Background(background).BorderLeft(3).BorderColor(border).Padding(8).Column(inner =>
                {
                    inner.Spacing(4);
                    foreach (var child in element.ChildNodes) Block(inner, child, images, depth);
                });
                break;
            case "hr":
                column.Item().PaddingVertical(4).LineHorizontal(0.6f).LineColor(Line);
                break;
            case "img":
                var src = element.GetAttribute("src") ?? "";
                if (src.StartsWith("/fichiers/", StringComparison.Ordinal) && Guid.TryParse(src["/fichiers/".Length..], out var id)
                    && images.TryGetValue(id, out var bytes))
                {
                    column.Item().AlignCenter().MaxHeight(260).Image(bytes).FitArea();
                }
                break;
            case "table":
                Table(column, element);
                break;
            default:
                foreach (var child in element.ChildNodes) Block(column, child, images, depth);
                break;
        }
    }

    private static void Table(ColumnDescriptor column, IElement table)
    {
        var rows = table.QuerySelectorAll("tr").ToList();
        var count = rows.Select(r => r.Children.Count(c => c.LocalName is "td" or "th")).DefaultIfEmpty(0).Max();
        if (count == 0) return;
        column.Item().Table(t =>
        {
            t.ColumnsDefinition(c => { for (var i = 0; i < count; i++) c.RelativeColumn(); });
            foreach (var row in rows)
            {
                var cells = row.Children.Where(c => c.LocalName is "td" or "th").ToList();
                foreach (var cell in cells)
                {
                    var header = cell.LocalName == "th";
                    var span = uint.TryParse(cell.GetAttribute("colspan"), out var cs) ? Math.Max(1, cs) : 1u;
                    t.Cell().ColumnSpan(span).Border(0.5f).BorderColor(Line).Background(header ? Tint : Colors.White).Padding(4)
                        .Text(x => Inline(x, cell, bold: header, size: 9));
                }
                var used = cells.Sum(c => uint.TryParse(c.GetAttribute("colspan"), out var cs) ? (int)Math.Max(1, cs) : 1);
                for (var i = used; i < count; i++) t.Cell().Border(0.5f).BorderColor(Line);
            }
        });
    }

    private static void Inline(TextDescriptor text, IElement element, bool bold = false, float? size = null)
    {
        void Walk(INode node, bool b, bool i, bool u, bool s)
        {
            switch (node)
            {
                case IText t:
                    var value = System.Text.RegularExpressions.Regex.Replace(t.Data, @"\s+", " ");
                    if (value.Length == 0) return;
                    var span = text.Span(value);
                    if (b) span.Bold();
                    if (i) span.Italic();
                    if (u) span.Underline();
                    if (s) span.Strikethrough();
                    if (size is { } fontSize) span.FontSize(fontSize);
                    break;
                case IElement e when e.LocalName == "br":
                    text.Span("\n");
                    break;
                case IElement e:
                    var link = e.LocalName == "a";
                    foreach (var child in e.ChildNodes)
                        Walk(child, b || e.LocalName is "strong" or "b", i || e.LocalName is "em" or "i",
                            u || e.LocalName == "u" || link, s || e.LocalName == "s");
                    break;
            }
        }
        foreach (var child in element.ChildNodes) Walk(child, bold, false, false, false);
    }

    // ------------------------------------------------------------------ Éléments communs

    private static void Header(IContainer container, string organization, string title, string subtitle, string meta)
    {
        container.Column(column =>
        {
            column.Item().Background(Indigo).PaddingVertical(6).PaddingHorizontal(10).Row(row =>
            {
                row.RelativeItem().Text(organization).FontColor(Colors.White).Bold().FontSize(9);
                row.ConstantItem(140).AlignRight().Text("DocuFlow · HSSE").FontColor("#C9C7FF").FontSize(8);
            });
            column.Item().PaddingTop(8).Text(title).Bold().FontSize(15);
            column.Item().Text(subtitle).FontColor(Muted).FontSize(9);
            column.Item().Text(meta).FontColor(Muted).FontSize(8);
            column.Item().PaddingTop(6).LineHorizontal(0.8f).LineColor(Line);
        });
    }

    private static void Footer(IContainer container, string note)
    {
        container.PaddingTop(6).Row(row =>
        {
            row.RelativeItem().Text(note).FontColor(Muted).FontSize(7);
            row.ConstantItem(80).AlignRight().Text(t =>
            {
                t.Span("Page ").FontColor(Muted).FontSize(7);
                t.CurrentPageNumber().FontColor(Muted).FontSize(7);
                t.Span(" / ").FontColor(Muted).FontSize(7);
                t.TotalPages().FontColor(Muted).FontSize(7);
            });
        });
    }

    private static void Watermark(IContainer container, string text, bool obsolete)
    {
        // Hors contraintes de mise en page : le filigrane peut déborder de la page sans erreur.
        container.AlignCenter().AlignMiddle().Unconstrained().OffsetX(-230).OffsetY(-260).Rotate(-30).Width(460).Column(column =>
        {
            for (var i = 0; i < (obsolete ? 3 : 7); i++)
            {
                column.Item().PaddingVertical(obsolete ? 50 : 26).AlignCenter()
                    .Text(text).FontSize(obsolete ? 40 : 14).Bold().FontColor(obsolete ? "#26E70000" : "#293E3C90");
            }
        });
    }
}
