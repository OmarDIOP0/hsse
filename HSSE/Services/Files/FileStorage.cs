using HSSE.Data;
using HSSE.Domain;
using HSSE.Services.Documents;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services.Files;

/// <summary>
/// Stockage des fichiers. Deux implémentations : <see cref="DatabaseFileStorage"/> (démo Render, disque éphémère)
/// et <see cref="LocalDiskFileStorage"/> (on-premise). Azure Blob / S3 pourront s'ajouter derrière la même interface.
/// Le nom stocké est toujours régénéré ; l'appelant valide le type réel et la taille avant d'enregistrer.
/// </summary>
public interface IFileStorage
{
    string Provider { get; }

    /// <summary>Ajoute le fichier au contexte (enregistré au prochain SaveChanges de l'appelant).</summary>
    Task<StoredFile> SaveAsync(byte[] data, string originalName, string contentType, string? uploadedById,
        CancellationToken ct = default);

    Task<byte[]?> ReadAsync(StoredFile file, CancellationToken ct = default);
}

internal static class StoredNames
{
    public static string New(string originalName)
    {
        var extension = Path.GetExtension(originalName).ToLowerInvariant();
        if (extension.Length > 10 || extension.Any(c => !char.IsLetterOrDigit(c) && c != '.')) extension = "";
        return $"{Guid.NewGuid():N}{extension}";
    }

    /// <summary>Nom d'affichage sans chemin ni caractères de contrôle.</summary>
    public static string Clean(string originalName)
    {
        var name = Path.GetFileName(originalName.Replace('\\', '/'));
        name = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return string.IsNullOrEmpty(name) ? "fichier" : name.Length > 200 ? name[^200..] : name;
    }
}

public sealed class DatabaseFileStorage(AppDbContext db) : IFileStorage
{
    public string Provider => "Database";

    public Task<StoredFile> SaveAsync(byte[] data, string originalName, string contentType, string? uploadedById,
        CancellationToken ct = default)
    {
        var file = new StoredFile
        {
            OriginalName = StoredNames.Clean(originalName),
            StoredName = StoredNames.New(originalName),
            ContentType = contentType,
            Size = data.LongLength,
            Sha256 = ContentHash.Sha256Hex(data),
            Provider = Provider,
            UploadedById = uploadedById,
            CreatedAt = DateTime.UtcNow,
        };
        db.StoredFiles.Add(file);
        db.StoredFileContents.Add(new StoredFileContent { FileId = file.Id, Data = data });
        return Task.FromResult(file);
    }

    public async Task<byte[]?> ReadAsync(StoredFile file, CancellationToken ct = default) =>
        await db.StoredFileContents.AsNoTracking()
            .Where(c => c.FileId == file.Id)
            .Select(c => c.Data)
            .FirstOrDefaultAsync(ct);
}

public sealed class LocalDiskFileStorage(AppDbContext db, IConfiguration configuration, IWebHostEnvironment environment)
    : IFileStorage
{
    public string Provider => "LocalDisk";

    private string Root
    {
        get
        {
            var configured = configuration["Storage:LocalPath"];
            var root = string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(environment.ContentRootPath, "App_Data", "files")
                : configured;
            Directory.CreateDirectory(root);
            return root;
        }
    }

    public async Task<StoredFile> SaveAsync(byte[] data, string originalName, string contentType, string? uploadedById,
        CancellationToken ct = default)
    {
        var file = new StoredFile
        {
            OriginalName = StoredNames.Clean(originalName),
            StoredName = StoredNames.New(originalName),
            ContentType = contentType,
            Size = data.LongLength,
            Sha256 = ContentHash.Sha256Hex(data),
            Provider = Provider,
            UploadedById = uploadedById,
            CreatedAt = DateTime.UtcNow,
        };
        await File.WriteAllBytesAsync(Path.Combine(Root, file.StoredName), data, ct);
        db.StoredFiles.Add(file);
        return file;
    }

    public async Task<byte[]?> ReadAsync(StoredFile file, CancellationToken ct = default)
    {
        // Le nom stocké est généré par le serveur : pas de traversée de répertoire possible.
        var path = Path.Combine(Root, Path.GetFileName(file.StoredName));
        return File.Exists(path) ? await File.ReadAllBytesAsync(path, ct) : null;
    }
}
