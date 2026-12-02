using System.Security.Cryptography;
using System.Text;
using HSSE.Domain;

namespace HSSE.Services.Documents;

/// <summary>
/// Empreinte SHA-256 du contenu figé d'une version : sections dans l'ordre (clé, titre, HTML) + empreinte du
/// fichier source éventuel. Toute modification d'un caractère change l'empreinte : c'est la preuve de la version lue.
/// </summary>
public static class ContentHash
{
    public static string Compute(IEnumerable<DocumentVersionSection> sections, string? sourceFileSha256 = null)
    {
        var builder = new StringBuilder();
        foreach (var section in sections.OrderBy(s => s.SortOrder).ThenBy(s => s.Key, StringComparer.Ordinal))
        {
            builder.Append(section.Key).Append('\u001f')
                .Append(section.Title).Append('\u001f')
                .Append(section.Html.Replace("\r\n", "\n")).Append('\u001e');
        }
        if (!string.IsNullOrEmpty(sourceFileSha256))
        {
            builder.Append("file:").Append(sourceFileSha256);
        }
        return Sha256Hex(Encoding.UTF8.GetBytes(builder.ToString()));
    }

    public static string Sha256Hex(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));
}
