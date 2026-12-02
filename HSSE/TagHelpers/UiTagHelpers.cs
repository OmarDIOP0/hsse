using HSSE.Services.Auth;
using Microsoft.AspNetCore.Mvc.Razor.Infrastructure;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace HSSE.TagHelpers;

/// <summary>
/// &lt;icon name="house" /&gt; → icône Lucide du sprite auto-hébergé (versionné pour le cache).
/// Décorative par défaut (aria-hidden) ; donner <c>label</c> pour une icône porteuse de sens.
/// </summary>
[HtmlTargetElement("icon", TagStructure = TagStructure.WithoutEndTag)]
public sealed class IconTagHelper(IFileVersionProvider versions) : TagHelper
{
    public required string Name { get; set; }
    public string? Size { get; set; }
    public string? Label { get; set; }
    public string? Class { get; set; }

    [ViewContext, HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = null!;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        var sprite = versions.AddFileVersionToPath(ViewContext.HttpContext.Request.PathBase, "/icons/sprite.svg");
        output.TagName = "svg";
        output.TagMode = TagMode.StartTagAndEndTag;
        var css = "icon" + (Size is null ? "" : $" icon--{Size}") + (Class is null ? "" : $" {Class}");
        output.Attributes.SetAttribute("class", css);
        if (Label is null)
        {
            output.Attributes.SetAttribute("aria-hidden", "true");
        }
        else
        {
            output.Attributes.SetAttribute("role", "img");
            output.Attributes.SetAttribute("aria-label", Label);
        }
        output.Attributes.SetAttribute("focusable", "false");
        output.Content.SetHtmlContent($"<use href=\"{sprite}#{System.Net.WebUtility.HtmlEncode(Name)}\"></use>");
    }
}

/// <summary>&lt;avatar name="Awa Ndiaye" size="sm" /&gt; → pastille à initiales, couleur stable par personne.</summary>
[HtmlTargetElement("avatar", TagStructure = TagStructure.WithoutEndTag)]
public sealed class AvatarTagHelper : TagHelper
{
    public required string Name { get; set; }
    public string? Size { get; set; }
    public string? Class { get; set; }

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        output.TagName = "span";
        output.TagMode = TagMode.StartTagAndEndTag;
        var tone = StableHash(Name) % 6;
        var css = $"avatar avatar--c{tone}" + (Size is null ? "" : $" avatar--{Size}") + (Class is null ? "" : $" {Class}");
        output.Attributes.SetAttribute("class", css);
        output.Attributes.SetAttribute("aria-hidden", "true");
        output.Content.SetContent(AppClaims.Initials(Name));
    }

    private static int StableHash(string value)
    {
        unchecked
        {
            var hash = 17;
            foreach (var c in value) hash = hash * 31 + c;
            return Math.Abs(hash % 1000);
        }
    }
}
