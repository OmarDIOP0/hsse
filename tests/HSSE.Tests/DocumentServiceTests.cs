using HSSE.Services.Documents;
using HSSE.Services.Files;

namespace HSSE.Tests;

public sealed class ContentSanitizerTests
{
    private readonly ContentSanitizer _sanitizer = new();

    [Fact]
    public void Scripts_handlers_and_styles_are_removed()
    {
        var html = _sanitizer.Clean("<p onclick=\"alert(1)\" style=\"color:red\">Texte<script>alert(1)</script></p><iframe src=\"https://x\"></iframe>");
        Assert.Equal("<p>Texte</p>", html);
    }

    [Fact]
    public void Callouts_tables_and_internal_images_are_kept()
    {
        var html = _sanitizer.Clean(
            "<div class=\"doc-callout doc-callout--danger evil\"><p>Danger</p></div>" +
            "<table><tbody><tr><td colspan=\"2\">A</td></tr></tbody></table>" +
            "<img src=\"/fichiers/0b5e6c1a-1b2c-4d3e-8f90-123456789abc\" alt=\"schéma\">");
        Assert.Contains("class=\"doc-callout doc-callout--danger\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("evil", html, StringComparison.Ordinal);
        Assert.Contains("colspan=\"2\"", html, StringComparison.Ordinal);
        Assert.Contains("src=\"/fichiers/", html, StringComparison.Ordinal);
    }

    [Fact]
    public void External_images_and_javascript_links_are_dropped()
    {
        var html = _sanitizer.Clean("<p><img src=\"https://tracker.example/pixel.png\"><a href=\"javascript:alert(1)\">x</a><a href=\"https://iso.org\">ISO</a></p>");
        Assert.DoesNotContain("tracker", html, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript:", html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://iso.org\"", html, StringComparison.Ordinal);
        Assert.Contains("rel=\"noopener noreferrer\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Plain_divs_are_unwrapped()
    {
        Assert.Equal("<p>A</p>", _sanitizer.Clean("<div><p>A</p></div>"));
    }
}

public sealed class VersionDiffTests
{
    [Fact]
    public void Word_changes_are_marked_and_html_is_encoded()
    {
        var result = VersionDiff.Compare(
            [("deroulement", "Déroulement", "<ol><li>Vérifier les twistlocks</li></ol>")],
            [("deroulement", "Déroulement", "<ol><li>Vérifier les twistlocks &lt;script&gt; avant levage</li></ol>")]);

        var section = Assert.Single(result);
        Assert.True(section.Changed);
        Assert.Equal(3, section.Added);
        Assert.Equal(0, section.Removed);
        Assert.Contains("<ins>", section.Html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", section.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void Identical_sections_are_unchanged()
    {
        var result = VersionDiff.Compare([("objet", "Objet", "<p>But</p>")], [("objet", "Objet", "<p>But</p>")]);
        Assert.False(Assert.Single(result).Changed);
    }
}

public sealed class FileValidatorTests
{
    [Theory]
    [InlineData(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31 }, "a.pdf", FileKinds.Pdf)]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0 }, "a.png", FileKinds.Png)]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, "a.jpg", FileKinds.Jpeg)]
    public void Real_type_is_detected_from_the_signature(byte[] data, string name, FileKinds expected)
    {
        Assert.Equal(expected, FileValidator.Detect(data, name).Kind);
    }

    [Fact]
    public void A_renamed_executable_is_refused()
    {
        Assert.Equal(FileKinds.None, FileValidator.Detect([0x4D, 0x5A, 0x90, 0x00], "photo.jpg").Kind);
    }
}
