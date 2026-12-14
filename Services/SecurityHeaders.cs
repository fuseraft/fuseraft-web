namespace fuseraft.Web.Services;

/// <summary>The browser-side defences every response carries: what the page may load, and that no other site may frame it.</summary>
public static class SecurityHeaders
{
    /// <summary>
    /// Scripts come only from this server. Images too, so a model reply steered by what it read can't send data away in an
    /// image's address. Styles allow inline ones, which Blazor's reconnect overlay and the pages' style attributes use.
    /// </summary>
    internal static string ContentSecurityPolicy(HttpRequest request)
    {
        var socket = (request.IsHttps ? "wss://" : "ws://") + request.Host.Value;
        return string.Join("; ",
            "default-src 'self'",
            "script-src 'self'",
            "style-src 'self' 'unsafe-inline'",
            "img-src 'self' data:",
            "font-src 'self'",
            $"connect-src 'self' {socket}",
            "object-src 'none'",
            "base-uri 'self'",
            "form-action 'self'",
            "frame-ancestors 'none'");
    }

    internal static void Apply(HttpContext http)
    {
        var headers = http.Response.Headers;
        headers.ContentSecurityPolicy = ContentSecurityPolicy(http.Request);
        // For browsers that predate frame-ancestors: an Approve button in a hidden frame is a clickjacking target.
        headers.XFrameOptions          = "DENY";
        headers.XContentTypeOptions    = "nosniff";
        // Setup and invite links carry their code in the address.
        headers["Referrer-Policy"]              = "same-origin";
        headers["Cross-Origin-Opener-Policy"]   = "same-origin";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=(), serial=(), bluetooth=(), hid=()";
    }

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use((http, next) =>
        {
            Apply(http);
            return next(http);
        });
}
