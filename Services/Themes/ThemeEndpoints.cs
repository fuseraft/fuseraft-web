using System.Security.Claims;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Themes;

/// <summary><c>/themes/{id}.css</c>: a theme's colours as a stylesheet, for anyone if it's shared, else for its maker.</summary>
public static class ThemeEndpoints
{
    public static void MapThemeEndpoints(this WebApplication app)
    {
        app.MapGet("/themes/{id}.css", (HttpContext http, string id, string? v, ThemeStore themes, UserStore users) =>
        {
            var me = users.Find(http.User.FindFirstValue(ClaimTypes.NameIdentifier));
            if (themes.Find(id) is not { } theme || !(theme.Shared || me is not null && theme.OwnerId == me.Id)) return Results.NotFound();
            http.Response.Headers.CacheControl = v == theme.Stamp
                ? (theme.Shared ? "public" : "private") + ", max-age=31536000, immutable"
                : "no-cache";
            return Results.Text(Themes.Css(theme), "text/css; charset=utf-8");
        }).AllowAnonymous();
    }
}
