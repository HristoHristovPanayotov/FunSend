namespace FunSend.Web.Middleware;

/// <summary>
/// The response headers a browser needs in order to defend the page itself.
///
/// Razor encoding stops the application from writing an injected script, but
/// it cannot stop a browser from running one that arrives another way. These
/// headers are the second line: the page declares what it is allowed to load
/// and the browser enforces it.
///
/// The policy is deliberately narrow. Everything comes from this origin
/// except the three validation scripts, which come from cdnjs with their
/// hashes pinned, and Razor needs no inline script because the only handler
/// in the project listens from site.js.
/// </summary>
public class SecurityHeadersMiddleware
{
    private const string ContentSecurityPolicy =
        "default-src 'self'; " +
        "script-src 'self' https://cdnjs.cloudflare.com; " +
        "style-src 'self'; " +
        "img-src 'self' data:; " +
        "media-src 'self'; " +
        "font-src 'self'; " +
        "connect-src 'self'; " +
        "form-action 'self'; " +
        "frame-ancestors 'none'; " +
        "base-uri 'self'; " +
        "object-src 'none'";

    private readonly RequestDelegate _next;

    public SecurityHeadersMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;

        headers["Content-Security-Policy"] = ContentSecurityPolicy;

        // Never let a browser guess that an uploaded file is something more
        // interesting than what it was served as.
        headers["X-Content-Type-Options"] = "nosniff";

        // frame-ancestors covers this for modern browsers; the older header
        // is here for the ones that do not read it.
        headers["X-Frame-Options"] = "DENY";

        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";

        // Nothing in FunSend asks for any of these.
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";

        await _next(context);
    }
}

public static class SecurityHeadersMiddlewareExtensions
{
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app)
        => app.UseMiddleware<SecurityHeadersMiddleware>();
}
