using System.Security.Cryptography;

namespace RagPoc.Web.Services;

/// <summary>
/// Adds the browser security headers to every response. The Content-Security-Policy is defence in depth for
/// rendered AI answers: even if markup slipped past the Markdown sanitizer, the browser would refuse to load
/// images or connect to other origins (the usual way an injected answer leaks data), and refuse to run scripts
/// that are not served by this app.
/// </summary>
public static class SecurityHeaders
{
    private const string NonceKey = "csp-nonce";

    /// <summary>The per-request nonce that lets the page's one inline script (Blazor's import map) run.</summary>
    public static string? GetNonce(HttpContext? context) => context?.Items[NonceKey] as string;

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app, bool isDevelopment)
    {
        // Development: hot reload / browser refresh connects to a local WebSocket on another port.
        var connectSources = isDevelopment ? "'self' ws://localhost:* wss://localhost:*" : "'self'";

        return app.Use(async (context, next) =>
        {
            // Hex rather than Base64, so the value needs no HTML encoding in the nonce attribute.
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            context.Items[NonceKey] = nonce;

            var headers = context.Response.Headers;
            headers.ContentSecurityPolicy = string.Join("; ",
                "default-src 'self'",
                $"script-src 'self' 'nonce-{nonce}'",
                "style-src 'self' 'unsafe-inline'", // style="…" attributes in the Razor markup
                "img-src 'self' data:",
                "font-src 'self'",
                $"connect-src {connectSources}",
                "object-src 'none'",
                "base-uri 'self'",
                "form-action 'self'",
                "frame-ancestors 'none'");
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            await next(context);
        });
    }
}
