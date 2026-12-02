using System.Globalization;
using Microsoft.AspNetCore.DataProtection;

namespace HSSE.Services.Reading;

/// <summary>Éléments scellés d'une signature de lecture.</summary>
public sealed record SignatureEvidence(string UserId, int CampaignId, int VersionId, string VersionHash, DateTime SignedAt, string Method)
{
    public string Canonical => string.Join('|', "docuflow-read-v1", UserId, CampaignId.ToString(CultureInfo.InvariantCulture),
        VersionId.ToString(CultureInfo.InvariantCulture), VersionHash, SignedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), Method);
}

/// <summary>
/// Scelle la preuve d'une signature de lecture. L'implémentation interne suffit pour une signature électronique simple ;
/// la valeur juridique exacte dépend du niveau exigé par DP World et la réglementation. Un prestataire de signature
/// qualifiée (horodatage, certificat) pourra être branché derrière cette interface sans toucher aux écrans.
/// </summary>
public interface ISignatureSealer
{
    string Provider { get; }
    string Seal(SignatureEvidence evidence);
    bool Verify(SignatureEvidence evidence, string seal);
}

/// <summary>Sceau interne : les éléments de la preuve chiffrés et authentifiés par les clés Data Protection (stockées en base).</summary>
public sealed class DataProtectionSignatureSealer(IDataProtectionProvider protection) : ISignatureSealer
{
    private readonly IDataProtector _protector = protection.CreateProtector("DocuFlow.ReadSignature.v1");

    public string Provider => "DocuFlow";

    public string Seal(SignatureEvidence evidence) => _protector.Protect(evidence.Canonical);

    public bool Verify(SignatureEvidence evidence, string seal)
    {
        try
        {
            return _protector.Unprotect(seal) == evidence.Canonical;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }
}
