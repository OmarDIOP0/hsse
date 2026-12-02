using System.Security.Cryptography;

namespace HSSE.Infrastructure;

/// <summary>
/// En-têtes de sécurité sur chaque réponse : CSP avec nonce (les seuls scripts en ligne autorisés portent
/// <c>nonce="@Context.CspNonce()"</c>), X-Content-Type-Options, Referrer-Policy, Permissions-Policy, anti-iframe.
/// HSTS est ajouté par UseHsts hors développement.
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    private const string NonceKey = "csp-nonce";

    public Task InvokeAsync(HttpContext context)
    {
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        context.Items[NonceKey] = nonce;

        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.ContentSecurityPolicy =
                "default-src 'self'; " +
                $"script-src 'self' 'nonce-{nonce}'; " +
                "style-src 'self' 'unsafe-inline'; " +
                "img-src 'self' data: blob:; " +
                "font-src 'self'; " +
                "connect-src 'self'; " +
                "media-src 'self' blob:; " +
                "worker-src 'self'; " +
                "manifest-src 'self'; " +
                "object-src 'none'; " +
                "base-uri 'self'; " +
                "form-action 'self'; " +
                "frame-ancestors 'none'";
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            headers["Permissions-Policy"] = "camera=(self), geolocation=(self), microphone=(), payment=()";
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            return Task.CompletedTask;
        });

        return next(context);
    }

    public static string GetNonce(HttpContext context) =>
        context.Items.TryGetValue(NonceKey, out var value) && value is string nonce ? nonce : string.Empty;
}

public static class CspExtensions
{
    /// <summary>Nonce CSP de la requête, à placer sur les balises &lt;script&gt; en ligne.</summary>
    public static string CspNonce(this HttpContext context) => SecurityHeadersMiddleware.GetNonce(context);
}
