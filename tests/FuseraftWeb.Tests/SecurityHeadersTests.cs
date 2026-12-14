using Microsoft.AspNetCore.Http;
using fuseraft.Web.Services;

namespace FuseraftWeb.Tests;

public sealed class SecurityHeadersTests
{
    private static IHeaderDictionary Headers(bool https)
    {
        var http = new DefaultHttpContext();
        http.Request.Scheme = https ? "https" : "http";
        http.Request.Host   = new HostString("fuseraft.example.com");
        SecurityHeaders.Apply(http);
        return http.Response.Headers;
    }

    [Fact]
    public void No_other_site_may_frame_the_pages()
    {
        var headers = Headers(https: true);
        Assert.Contains("frame-ancestors 'none'", headers.ContentSecurityPolicy.ToString());
        Assert.Equal("DENY", headers.XFrameOptions.ToString());
        Assert.Equal("nosniff", headers.XContentTypeOptions.ToString());
        Assert.Equal("same-origin", headers["Referrer-Policy"].ToString());
    }

    [Fact]
    public void Scripts_and_images_come_only_from_this_server()
    {
        var csp = Headers(https: true).ContentSecurityPolicy.ToString();
        Assert.Contains("script-src 'self';", csp);
        Assert.Contains("img-src 'self' data:;", csp);
        Assert.DoesNotContain("unsafe-eval", csp);
        Assert.DoesNotContain("https:", csp);
    }

    [Fact]
    public void The_page_connection_uses_the_requests_scheme()
    {
        Assert.Contains("connect-src 'self' wss://fuseraft.example.com;", Headers(https: true).ContentSecurityPolicy.ToString());
        Assert.Contains("connect-src 'self' ws://fuseraft.example.com;", Headers(https: false).ContentSecurityPolicy.ToString());
    }
}
