namespace EduFlow.Web.Middleware;

public sealed class SecurityHeadersMiddleware(RequestDelegate next, IConfiguration configuration)
{
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' https://fonts.googleapis.com; font-src 'self' https://fonts.gstatic.com; img-src 'self' data:; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

    private readonly string? contentSecurityPolicyHeader = ResolveContentSecurityPolicyHeader(
        configuration["Security:Csp:Mode"]);

    public async Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            headers["X-Frame-Options"] = "DENY";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";

            if (contentSecurityPolicyHeader is not null)
            {
                headers[contentSecurityPolicyHeader] = ContentSecurityPolicy;
            }

            return Task.CompletedTask;
        });

        await next(context);
    }

    private static string? ResolveContentSecurityPolicyHeader(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "enforce" => "Content-Security-Policy",
        "reportonly" => "Content-Security-Policy-Report-Only",
        "off" => null,
        _ => throw new InvalidOperationException(
            "Security:Csp:Mode must be 'ReportOnly', 'Enforce', or 'Off'.")
    };
}