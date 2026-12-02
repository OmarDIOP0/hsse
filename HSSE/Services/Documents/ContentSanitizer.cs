using AngleSharp.Dom;
using Ganss.Xss;

namespace HSSE.Services.Documents;

/// <summary>
/// Nettoie le HTML produit par l'éditeur avant enregistrement (liste blanche stricte) :
/// aucun script, aucun style en ligne, images uniquement servies par DocuFlow (/fichiers/…).
/// </summary>
public sealed class ContentSanitizer
{
    private readonly HtmlSanitizer _sanitizer;

    public ContentSanitizer()
    {
        _sanitizer = new HtmlSanitizer(new HtmlSanitizerOptions
        {
            AllowedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "p", "br", "h3", "h4", "strong", "b", "em", "i", "u", "s", "ul", "ol", "li", "blockquote", "hr",
                "a", "img", "table", "thead", "tbody", "tr", "th", "td", "colgroup", "col", "div",
            },
            AllowedAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "href", "src", "alt", "title", "colspan", "rowspan", "class",
            },
            AllowedClasses = new HashSet<string>(StringComparer.Ordinal)
            {
                "doc-callout", "doc-callout--info", "doc-callout--warning", "doc-callout--danger",
            },
            AllowedSchemes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "http", "https", "mailto" },
            UriAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "href", "src" },
            AllowedCssProperties = new HashSet<string>(),
        });
        _sanitizer.PostProcessNode += (_, e) =>
        {
            if (e.Node is not IElement element) return;
            switch (element.TagName.ToLowerInvariant())
            {
                case "img" when !(element.GetAttribute("src") ?? "").StartsWith("/fichiers/", StringComparison.Ordinal):
                    element.Remove();
                    break;
                case "a":
                    element.SetAttribute("rel", "noopener noreferrer");
                    element.SetAttribute("target", "_blank");
                    break;
                case "div" when !(element.ClassName ?? "").Contains("doc-callout", StringComparison.Ordinal):
                    // Les seuls div autorisés sont les encadrés : sinon on garde le contenu, pas le conteneur.
                    element.Replace([.. element.ChildNodes]);
                    break;
            }
        };
    }

    public string Clean(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;
        var clean = _sanitizer.Sanitize(html).Trim();
        return clean is "<p></p>" ? string.Empty : clean;
    }
}
