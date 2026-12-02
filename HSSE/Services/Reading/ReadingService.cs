using System.Text.RegularExpressions;
using HSSE.Data;
using HSSE.Domain;
using HSSE.Infrastructure;
using HSSE.Services.Documents;
using HSSE.Services.Files;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services.Reading;

public sealed class SignRequest
{
    /// <summary>« pin » ou « password ».</summary>
    public string Method { get; set; } = "password";

    public string? Secret { get; set; }
    public bool Acknowledged { get; set; }
    public bool ScrolledToEnd { get; set; }

    /// <summary>Signature manuscrite facultative : PNG en data URL.</summary>
    public string? SignatureImage { get; set; }
}

public sealed record ReadContext(Document Document, DocumentVersion Version, ReadingCampaign Campaign, ReadSignature Signature,
    int MinSeconds, bool HasPin);

public sealed record ToSignItem(int DocumentId, string Title, string Code, string TypeIcon, string Department, int VersionNumber,
    DateTime DueAt, DateTime LaunchedAt, SignatureStatus Status, DateTime? SignedAt, int ReminderCount);

/// <summary>
/// Signature de lecture obligatoire : campagne créée à la publication pour la population ciblée, lecture complète
/// (défilement jusqu'à la fin + temps minimum mesuré côté serveur), confirmation d'identité (PIN ou mot de passe),
/// preuve figée (date UTC, IP, appareil, empreinte SHA-256 de la version, sceau).
/// </summary>
public sealed partial class ReadingService(
    AppDbContext db,
    CurrentUser user,
    AudienceResolver audience,
    ISettingsService settings,
    NotificationService notifications,
    AuditService audit,
    ISignatureSealer sealer,
    IFileStorage files,
    UserManager<ApplicationUser> users,
    IPasswordHasher<ApplicationUser> hasher,
    IHttpContextAccessor http)
{
    private const int MaxSignatureImageBytes = 400 * 1024;

    // ------------------------------------------------------------------ Campagnes

    /// <summary>Crée la campagne de lecture d'une version publiée (enregistrée au SaveChanges de l'appelant).</summary>
    public async Task<ReadingCampaign> LaunchCampaignAsync(Document document, DocumentVersion version, DateTime now, CancellationToken ct = default)
    {
        var dueDays = await settings.GetIntAsync(SettingKeys.ReadingDueDays, 10, ct);
        var readers = await audience.UserIdsAsync(document.Id, ct);
        var campaign = new ReadingCampaign
        {
            DocumentId = document.Id,
            Version = version,
            LaunchedAt = now,
            DueAt = now.AddDays(dueDays),
            LaunchedById = string.IsNullOrEmpty(user.Id) ? null : user.Id,
            Status = readers.Count == 0 ? CampaignStatus.Closed : CampaignStatus.Active,
            ClosedAt = readers.Count == 0 ? now : null,
        };
        foreach (var reader in readers)
        {
            campaign.Signatures.Add(new ReadSignature { UserId = reader });
        }
        db.ReadingCampaigns.Add(campaign);

        await notifications.NotifyAsync(readers, new NotificationService.Message(
            NotificationType.SignatureRequest, NotificationSeverity.Warning,
            $"À lire et signer : {document.Title} (v{version.Number})",
            $"{document.Code}. Échéance le {DakarTime.LongDate(campaign.DueAt)}."
                + (string.IsNullOrWhiteSpace(version.ChangeSummary) ? "" : $" Changements : {version.ChangeSummary}"),
            $"/documents/{document.Id}/lire", DedupKey: $"sign-request:{version.Id}"), ct);
        return campaign;
    }

    // ------------------------------------------------------------------ Lecture

    /// <summary>Lecture à signer de l'utilisateur sur la version en vigueur ; l'heure d'ouverture est notée côté serveur.</summary>
    public async Task<ReadContext?> OpenAsync(int documentId, CancellationToken ct = default)
    {
        var document = await db.Documents.Include(d => d.DocumentType).Include(d => d.Department)
            .FirstOrDefaultAsync(d => d.Id == documentId, ct);
        if (document?.CurrentVersionId is null) return null;

        var signature = await db.ReadSignatures.Include(s => s.Campaign).ThenInclude(c => c!.Version).ThenInclude(v => v!.Sections)
            .Where(s => s.UserId == user.Id && s.Campaign!.DocumentId == documentId && s.Campaign.VersionId == document.CurrentVersionId)
            .OrderByDescending(s => s.Campaign!.LaunchedAt)
            .FirstOrDefaultAsync(ct);
        if (signature is null) return null;

        if (signature.Status == SignatureStatus.Pending && signature.OpenedAt is null)
        {
            signature.OpenedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        var hasPin = await db.Users.Where(u => u.Id == user.Id).Select(u => u.SignaturePinHash != null).FirstAsync(ct);
        var minSeconds = await settings.GetIntAsync(SettingKeys.ReadingMinSeconds, 30, ct);
        return new ReadContext(document, signature.Campaign!.Version!, signature.Campaign, signature, minSeconds, hasPin);
    }

    public async Task<OperationResult<ReadSignature>> SignAsync(int documentId, SignRequest request, CancellationToken ct = default)
    {
        var context = await OpenAsync(documentId, ct);
        if (context is null) return OperationResult<ReadSignature>.Denied("Aucune lecture à signer pour vous sur ce document.");
        var (document, version, campaign, signature) = (context.Document, context.Version, context.Campaign, context.Signature);
        if (signature.Status == SignatureStatus.Signed) return OperationResult<ReadSignature>.Fail("Vous avez déjà signé cette version.");
        if (campaign.Status == CampaignStatus.Closed) return OperationResult<ReadSignature>.Fail("Cette campagne de lecture est clôturée.");

        if (!request.Acknowledged) return OperationResult<ReadSignature>.Fail("Cochez « J'ai lu et compris ce document ».");
        if (!request.ScrolledToEnd) return OperationResult<ReadSignature>.Fail("Faites défiler le document jusqu'à la fin avant de signer.");

        var now = DateTime.UtcNow;
        var readSeconds = (int)(now - (signature.OpenedAt ?? now)).TotalSeconds;
        if (readSeconds < context.MinSeconds)
            return OperationResult<ReadSignature>.Fail($"Prenez le temps de lire : encore {context.MinSeconds - readSeconds} secondes.");

        // Confirmation d'identité (les échecs comptent pour le verrouillage du compte).
        var account = await users.FindByIdAsync(user.Id);
        if (account is null) return OperationResult<ReadSignature>.Denied();
        if (await users.IsLockedOutAsync(account))
            return OperationResult<ReadSignature>.Fail("Trop d'essais : votre compte est bloqué 15 minutes.");

        var method = request.Method == "pin" ? SignatureMethod.Pin : SignatureMethod.Password;
        var secret = request.Secret ?? string.Empty;
        var valid = method == SignatureMethod.Pin
            ? account.SignaturePinHash is not null
              && hasher.VerifyHashedPassword(account, account.SignaturePinHash, secret) != PasswordVerificationResult.Failed
            : await users.CheckPasswordAsync(account, secret);
        if (!valid)
        {
            await users.AccessFailedAsync(account);
            var locked = await users.IsLockedOutAsync(account);
            return OperationResult<ReadSignature>.Fail(locked
                ? "Trop d'essais : votre compte est bloqué 15 minutes."
                : method == SignatureMethod.Pin ? "Code PIN incorrect." : "Mot de passe incorrect.");
        }
        await users.ResetAccessFailedCountAsync(account);

        // Signature manuscrite facultative.
        if (!string.IsNullOrEmpty(request.SignatureImage))
        {
            var image = DecodePng(request.SignatureImage);
            if (image is null) return OperationResult<ReadSignature>.Fail("Signature manuscrite illisible : effacez-la et recommencez.");
            var stored = await files.SaveAsync(image, $"signature-{account.EmployeeNumber}.png", "image/png", account.Id, ct);
            signature.SignatureImageId = stored.Id;
        }

        var hash = version.ContentHash ?? ContentHash.Compute(version.Sections);
        var context2 = http.HttpContext;
        signature.Status = SignatureStatus.Signed;
        signature.SignedAt = now;
        signature.Method = method;
        signature.VersionHash = hash;
        signature.ReadSeconds = readSeconds;
        signature.ScrolledToEnd = true;
        signature.IpAddress = context2?.Connection.RemoteIpAddress?.ToString();
        var agent = context2?.Request.Headers.UserAgent.ToString();
        signature.UserAgent = string.IsNullOrEmpty(agent) ? null : agent[..Math.Min(400, agent.Length)];
        signature.SealProvider = sealer.Provider;
        signature.Seal = sealer.Seal(Evidence(signature, version.Id, hash, now, method));

        // Tout le monde a signé : campagne clôturée.
        var remaining = await db.ReadSignatures.CountAsync(s => s.CampaignId == campaign.Id && s.Status == SignatureStatus.Pending
                                                                 && s.Id != signature.Id, ct);
        if (remaining == 0)
        {
            campaign.Status = CampaignStatus.Closed;
            campaign.ClosedAt = now;
        }

        audit.Add(AuditActions.Signed, $"Signature de lecture de « {document.Title} » v{version.Number}", nameof(Document), document.Id,
            new { version = version.Number, hash, method = method.ToString(), readSeconds, campaign = campaign.Id });
        await db.SaveChangesAsync(ct);
        return OperationResult<ReadSignature>.Success(signature);
    }

    public SignatureEvidence Evidence(ReadSignature signature, int versionId, string hash, DateTime signedAt, SignatureMethod method) =>
        new(signature.UserId, signature.CampaignId, versionId, hash, signedAt, method.ToString());

    /// <summary>Vérifie le sceau d'une signature enregistrée (preuve non modifiée depuis la signature).</summary>
    public bool VerifySeal(ReadSignature signature, int versionId) =>
        signature is { Status: SignatureStatus.Signed, Seal: not null, VersionHash: not null, SignedAt: not null, Method: not null }
        && sealer.Verify(Evidence(signature, versionId, signature.VersionHash, signature.SignedAt.Value, signature.Method.Value), signature.Seal);

    // ------------------------------------------------------------------ Liste « À signer »

    public async Task<IReadOnlyList<ToSignItem>> MineAsync(CancellationToken ct = default) =>
        await db.ReadSignatures.AsNoTracking()
            .Where(s => s.UserId == user.Id && s.Campaign!.Document!.Status != DocumentStatus.Archived
                        && s.Campaign.VersionId == s.Campaign.Document.CurrentVersionId
                        && (s.Status == SignatureStatus.Pending ? s.Campaign.Status == CampaignStatus.Active : s.SignedAt > DateTime.UtcNow.AddDays(-90)))
            .OrderBy(s => s.Status).ThenBy(s => s.Campaign!.DueAt)
            .Select(s => new ToSignItem(s.Campaign!.DocumentId, s.Campaign.Document!.Title, s.Campaign.Document.Code,
                s.Campaign.Document.DocumentType!.Icon, s.Campaign.Document.Department!.Name, s.Campaign.Version!.Number,
                s.Campaign.DueAt, s.Campaign.LaunchedAt, s.Status, s.SignedAt, s.ReminderCount))
            .ToListAsync(ct);

    public Task<int> PendingCountAsync(CancellationToken ct = default) =>
        db.ReadSignatures.CountAsync(s => s.UserId == user.Id && s.Status == SignatureStatus.Pending
                                          && s.Campaign!.Status == CampaignStatus.Active
                                          && s.Campaign.Document!.Status != DocumentStatus.Archived, ct);

    // ------------------------------------------------------------------ Relance manuelle

    /// <summary>Relance en un clic des retardataires (une fois par 24 h et par personne au plus).</summary>
    public async Task<OperationResult<int>> RemindAsync(int documentId, DocumentAccess access, CancellationToken ct = default)
    {
        var document = await db.Documents.FirstOrDefaultAsync(d => d.Id == documentId, ct);
        if (document is null) return OperationResult<int>.Fail("Document introuvable.");
        if (!access.CanSeeSignatureDetails(document)) return OperationResult<int>.Denied();

        var now = DateTime.UtcNow;
        var pending = await db.ReadSignatures.Include(s => s.Campaign).ThenInclude(c => c!.Version)
            .Where(s => s.Campaign!.DocumentId == documentId && s.Campaign.Status == CampaignStatus.Active
                        && s.Campaign.VersionId == document.CurrentVersionId && s.Status == SignatureStatus.Pending)
            .ToListAsync(ct);
        var due = pending.Where(s => s.LastReminderAt is null || s.LastReminderAt < now.AddHours(-24)).ToList();
        if (pending.Count == 0) return OperationResult<int>.Fail("Tout le monde a déjà signé.");
        if (due.Count == 0) return OperationResult<int>.Fail("Les retardataires ont déjà été relancés il y a moins de 24 heures.");

        foreach (var signature in due)
        {
            signature.LastReminderAt = now;
            signature.ReminderCount++;
        }
        var campaign = due[0].Campaign!;
        await notifications.NotifyAsync(due.Select(s => s.UserId), new NotificationService.Message(
            NotificationType.SignatureReminder, NotificationSeverity.Warning,
            $"Rappel : {document.Title} à lire et signer",
            $"Relance de {user.Name}. Échéance : {DakarTime.LongDate(campaign.DueAt)}.",
            $"/documents/{document.Id}/lire"), ct);
        audit.Add(AuditActions.WorkflowTransition, $"Relance manuelle de {due.Count} personne(s) pour « {document.Title} »",
            nameof(Document), document.Id);
        await db.SaveChangesAsync(ct);
        return OperationResult<int>.Success(due.Count);
    }

    // ------------------------------------------------------------------ PIN de signature

    public async Task<OperationResult<bool>> SetPinAsync(string? currentPassword, string? pin, string? confirm, CancellationToken ct = default)
    {
        var account = await users.FindByIdAsync(user.Id);
        if (account is null) return OperationResult<bool>.Denied();
        if (pin is null || !PinFormat().IsMatch(pin)) return OperationResult<bool>.Fail("Le PIN comporte 4 à 6 chiffres.");
        if (pin != confirm) return OperationResult<bool>.Fail("Les deux PIN ne correspondent pas.");
        if (pin.Distinct().Count() == 1 || "0123456789".Contains(pin, StringComparison.Ordinal) || "9876543210".Contains(pin, StringComparison.Ordinal))
            return OperationResult<bool>.Fail("PIN trop simple (chiffres identiques ou suite) : choisissez-en un autre.");
        if (!await users.CheckPasswordAsync(account, currentPassword ?? string.Empty))
            return OperationResult<bool>.Fail("Mot de passe actuel incorrect.");

        account.SignaturePinHash = hasher.HashPassword(account, pin);
        await users.UpdateAsync(account);
        await audit.LogAsync(AuditActions.RightsChanged, "Code PIN de signature défini", "ApplicationUser", account.Id, ct: ct);
        return OperationResult<bool>.Success(true);
    }

    private static byte[]? DecodePng(string dataUrl)
    {
        const string prefix = "data:image/png;base64,";
        if (!dataUrl.StartsWith(prefix, StringComparison.Ordinal)) return null;
        try
        {
            var bytes = Convert.FromBase64String(dataUrl[prefix.Length..]);
            return bytes.Length <= MaxSignatureImageBytes && FileValidator.Detect(bytes, "signature.png").Kind == FileKinds.Png ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^\d{4,6}$")]
    private static partial Regex PinFormat();
}
