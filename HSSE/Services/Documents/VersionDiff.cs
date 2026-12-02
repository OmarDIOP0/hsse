using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace HSSE.Services.Documents;

/// <summary>
/// Comparaison visuelle de deux versions : texte de chaque section découpé en blocs (paragraphes, puces, cellules),
/// différence mot à mot (plus longue sous-séquence commune), rendu en &lt;ins&gt; / &lt;del&gt; encodé.
/// </summary>
public static partial class VersionDiff
{
    public sealed record SectionDiff(string Key, string Title, string Html, bool Changed, int Added, int Removed);

    public static IReadOnlyList<SectionDiff> Compare(
        IReadOnlyList<(string Key, string Title, string Html)> from,
        IReadOnlyList<(string Key, string Title, string Html)> to)
    {
        var keys = to.Select(s => s.Key).Concat(from.Select(s => s.Key)).Distinct().ToList();
        var result = new List<SectionDiff>();
        foreach (var key in keys)
        {
            var a = from.FirstOrDefault(s => s.Key == key);
            var b = to.FirstOrDefault(s => s.Key == key);
            var title = b.Title ?? a.Title ?? key;
            var (html, added, removed) = Diff(Tokens(a.Html), Tokens(b.Html));
            result.Add(new SectionDiff(key, title, html, added + removed > 0, added, removed));
        }
        return result;
    }

    /// <summary>Texte d'un fragment HTML découpé en mots, avec un marqueur de fin de bloc.</summary>
    public static List<string> Tokens(string? html)
    {
        if (string.IsNullOrEmpty(html)) return [];
        var text = BlockEnd().Replace(html, "\n");
        text = Tag().Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        var tokens = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            var words = line.Split([' ', '\t', '\r', ' '], StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            tokens.AddRange(words);
            tokens.Add("\n");
        }
        return tokens;
    }

    private static (string Html, int Added, int Removed) Diff(List<string> a, List<string> b)
    {
        // Garde-fou mémoire : au-delà, comparaison bloc par bloc grossière (tout l'ancien supprimé, tout le nouveau ajouté).
        if ((long)a.Count * b.Count > 4_000_000)
        {
            return a.SequenceEqual(b) ? (Render([.. a.Select(t => (0, t))]), 0, 0)
                : (Render([.. a.Select(t => (-1, t)), .. b.Select(t => (1, t))]), b.Count, a.Count);
        }

        var lcs = new int[a.Count + 1, b.Count + 1];
        for (var i = a.Count - 1; i >= 0; i--)
        for (var j = b.Count - 1; j >= 0; j--)
            lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

        var ops = new List<(int Op, string Token)>();
        int x = 0, y = 0, added = 0, removed = 0;
        while (x < a.Count && y < b.Count)
        {
            if (a[x] == b[y]) { ops.Add((0, a[x])); x++; y++; }
            else if (lcs[x + 1, y] >= lcs[x, y + 1]) { ops.Add((-1, a[x++])); if (a[x - 1] != "\n") removed++; }
            else { ops.Add((1, b[y++])); if (b[y - 1] != "\n") added++; }
        }
        while (x < a.Count) { ops.Add((-1, a[x++])); if (a[x - 1] != "\n") removed++; }
        while (y < b.Count) { ops.Add((1, b[y++])); if (b[y - 1] != "\n") added++; }
        return (Render(ops), added, removed);
    }

    private static string Render(List<(int Op, string Token)> ops)
    {
        var html = new StringBuilder("<p>");
        var current = 0;
        foreach (var (op, token) in ops)
        {
            if (token == "\n")
            {
                if (current != 0) { html.Append(current < 0 ? "</del>" : "</ins>"); current = 0; }
                // Un saut de bloc supprimé ne casse pas le rendu : on garde la mise en page de la version la plus récente.
                if (op >= 0) html.Append("</p><p>");
                continue;
            }

            if (op != current)
            {
                if (current != 0) html.Append(current < 0 ? "</del>" : "</ins>");
                if (op != 0) html.Append(op < 0 ? "<del>" : "<ins>");
                current = op;
            }
            html.Append(WebUtility.HtmlEncode(token)).Append(' ');
        }
        if (current != 0) html.Append(current < 0 ? "</del>" : "</ins>");
        html.Append("</p>");
        return html.ToString().Replace("<p></p>", string.Empty, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"</(p|li|h3|h4|tr|td|th|div|blockquote)>|<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEnd();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tag();
}
