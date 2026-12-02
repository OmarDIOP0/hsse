using System.IO.Compression;

namespace HSSE.Services.Files;

[Flags]
public enum FileKinds
{
    None = 0,
    Pdf = 1,
    Png = 2,
    Jpeg = 4,
    Webp = 8,
    Docx = 16,
    Xlsx = 32,
    Images = Png | Jpeg | Webp,
    Documents = Pdf | Docx,
    Evidence = Images | Pdf | Docx | Xlsx,
}

/// <summary>
/// Vérifie le type RÉEL d'un fichier (signature binaire, pas l'extension ni l'en-tête du navigateur) et sa taille.
/// Le type de contenu renvoyé est celui détecté : c'est lui qui est stocké et servi.
/// </summary>
public static class FileValidator
{
    public const long MaxBytes = 20 * 1024 * 1024;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04];

    public sealed record Result(bool Ok, string? ContentType, string? Error, byte[]? Data);

    public static async Task<Result> ReadAsync(IFormFile? file, FileKinds allowed, CancellationToken ct = default)
    {
        if (file is null || file.Length == 0) return Fail("Aucun fichier reçu.");
        if (file.Length > MaxBytes) return Fail("Fichier trop volumineux : 20 Mo maximum.");

        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ct);
        var data = buffer.ToArray();
        var (kind, contentType) = Detect(data, file.FileName);
        if (kind == FileKinds.None || !allowed.HasFlag(kind))
        {
            return Fail($"Type de fichier non accepté. Formats autorisés : {Describe(allowed)}.");
        }
        return new Result(true, contentType, null, data);
    }

    public static (FileKinds Kind, string ContentType) Detect(ReadOnlySpan<byte> data, string fileName)
    {
        if (data.StartsWith("%PDF-"u8)) return (FileKinds.Pdf, "application/pdf");
        if (data.StartsWith(PngSignature)) return (FileKinds.Png, "image/png");
        if (data.StartsWith(JpegSignature)) return (FileKinds.Jpeg, "image/jpeg");
        if (data.Length > 12 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8))
            return (FileKinds.Webp, "image/webp");
        if (data.StartsWith(ZipSignature)) return DetectOffice(data.ToArray(), fileName);
        return (FileKinds.None, "application/octet-stream");
    }

    private static (FileKinds, string) DetectOffice(byte[] data, string fileName)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
            var names = zip.Entries.Select(e => e.FullName).ToList();
            if (!names.Contains("[Content_Types].xml")) return (FileKinds.None, "application/octet-stream");
            var extension = Path.GetExtension(fileName).ToLowerInvariant();
            if (names.Any(n => n.StartsWith("word/", StringComparison.Ordinal)) && extension == ".docx")
                return (FileKinds.Docx, "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
            if (names.Any(n => n.StartsWith("xl/", StringComparison.Ordinal)) && extension == ".xlsx")
                return (FileKinds.Xlsx, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        }
        catch (InvalidDataException)
        {
            // Archive corrompue : refusée.
        }
        return (FileKinds.None, "application/octet-stream");
    }

    public static string Describe(FileKinds kinds)
    {
        var labels = new List<string>();
        if (kinds.HasFlag(FileKinds.Pdf)) labels.Add("PDF");
        if (kinds.HasFlag(FileKinds.Png)) labels.Add("PNG");
        if (kinds.HasFlag(FileKinds.Jpeg)) labels.Add("JPEG");
        if (kinds.HasFlag(FileKinds.Webp)) labels.Add("WebP");
        if (kinds.HasFlag(FileKinds.Docx)) labels.Add("Word (DOCX)");
        if (kinds.HasFlag(FileKinds.Xlsx)) labels.Add("Excel (XLSX)");
        return string.Join(", ", labels);
    }

    private static Result Fail(string error) => new(false, null, error, null);
}
