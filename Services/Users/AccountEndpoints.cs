using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Email;

namespace fuseraft.Web.Services.Users;

/// <summary>The form posts behind the sign-in, setup and sign-out pages, which Blazor's interactive pages can't set cookies from.</summary>
public static class AccountEndpoints
{
    public static void MapAccountEndpoints(this WebApplication app)
    {
        var account = app.MapGroup("/account");

        account.MapPost("/login", async (HttpContext http, UserStore users, ServerAudit audit, IOptions<AuthOptions> auth,
            [FromForm] string? userName, [FromForm] string? password, [FromForm] string? returnUrl) =>
        {
            if (!auth.Value.LocalAccounts)
                return Results.Redirect(LoginUrl("Password sign-in is turned off.", returnUrl));
            if (users.CheckPassword(userName, password) is not { } user)
            {
                RecordFailedSignIn(audit, users, userName, AuditActor.AddressOf(http));
                return Results.Redirect(LoginUrl("Wrong username or password.", returnUrl));
            }
            await SignInAsync(http, user, "password", audit);
            return Results.LocalRedirect(SafeReturn(returnUrl));
        }).AllowAnonymous().RequireRateLimiting("sign-in");

        account.MapPost("/setup", async (HttpContext http, UserStore users, ServerAudit audit, [FromForm] string? code,
            [FromForm] string? userName, [FromForm] string? password, [FromForm] string? confirm) =>
        {
            string Back(string error) => $"/setup?code={Uri.EscapeDataString(code ?? "")}&error={Uri.EscapeDataString(error)}";

            if (!users.IsEmpty || !users.CheckSetupCode(code))
                return Results.Redirect("/login?error=" + Uri.EscapeDataString("Setup is finished or the code is wrong."));
            if (password != confirm) return Results.Redirect(Back("The passwords don't match."));
            WebUser user;
            try
            {
                user = users.Create(userName ?? "", password ?? "", isAdmin: true,
                    AuditActor.Visitor("password", AuditActor.AddressOf(http)), how: "the first account, at /setup");
            }
            catch (ArgumentException ex) { return Results.Redirect(Back(ex.Message)); }
            await SignInAsync(http, user, "password", audit);
            return Results.LocalRedirect("/");
        }).AllowAnonymous().RequireRateLimiting("sign-in");

        account.MapPost("/signup", async (HttpContext http, UserStore users, InviteStore invites, ServerAudit audit, IOptions<AuthOptions> auth,
            [FromForm] string? code, [FromForm] string? userName, [FromForm] string? password, [FromForm] string? confirm) =>
        {
            string Back(string error) => $"/signup?code={Uri.EscapeDataString(code ?? "")}&error={Uri.EscapeDataString(error)}";

            if (!auth.Value.LocalAccounts)
                return Results.Redirect(LoginUrl("Password sign-in is turned off.", null));
            if (password != confirm) return Results.Redirect(Back("The passwords don't match."));
            WebUser user;
            var visitor = AuditActor.Visitor("password", AuditActor.AddressOf(http));
            try { user = invites.Redeem(code, id => users.Create(userName ?? "", password ?? "", isAdmin: false, visitor, how: $"invite {id}"), visitor); }
            catch (ArgumentException ex)
            {
                audit.Record(AuditEvents.Auth, AuditEvents.SignUpFailed, visitor,
                    UserStore.LooksLikeName(userName) ? userName!.Trim().ToLowerInvariant() : null, ex.Message, outcome: "failed");
                return Results.Redirect(Back(ex.Message));
            }
            await SignInAsync(http, user, "password", audit);
            return Results.LocalRedirect("/");
        }).AllowAnonymous().RequireRateLimiting("sign-in");

        account.MapGet("/oidc", (HttpContext http, IOptions<AuthOptions> auth, string? returnUrl, bool? link) =>
        {
            if (!auth.Value.Oidc.Enabled) return Results.Redirect(LoginUrl("Single sign-on isn't configured.", returnUrl));
            var properties = new AuthenticationProperties { RedirectUri = SafeReturn(returnUrl) };
            if (link == true && http.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } id)
                properties.Items[OidcSignIn.LinkItem] = id;
            return Results.Challenge(properties, [OpenIdConnectDefaults.AuthenticationScheme]);
        }).AllowAnonymous();

        // Signed in, so a link only ever confirms an address for the account it was sent from.
        account.MapGet("/email/confirm", (HttpContext http, UserStore users, EmailConfirmation confirmation, string? token) =>
        {
            if (users.Find(http.User.FindFirstValue(ClaimTypes.NameIdentifier)) is not { } user ||
                confirmation.Check(user, token) is not { } address)
                return Results.LocalRedirect("/account?email=invalid");
            users.Update(user.Id, u => u.Email = address, AuditActor.Of(user, "web", AuditActor.AddressOf(http)));
            return Results.LocalRedirect("/account?email=confirmed");
        });

        account.MapPost("/logout", async (HttpContext http, UserStore users, ServerAudit audit) =>
        {
            if (users.Find(http.User.FindFirstValue(ClaimTypes.NameIdentifier)) is { } user)
                audit.Record(AuditEvents.Auth, AuditEvents.SignOut, AuditActor.Of(user, "web", AuditActor.AddressOf(http)), user.UserName);
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.LocalRedirect("/login");
        }).WithMetadata(new RequireAntiforgeryTokenAttribute());
    }

    private static Task SignInAsync(HttpContext http, WebUser user, string method, ServerAudit audit)
    {
        audit.Record(AuditEvents.Auth, AuditEvents.SignIn, AuditActor.Of(user, method, AuditActor.AddressOf(http)), user.UserName);
        return http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, UserClaims.Principal(user, method));
    }

    /// <summary>A failed password sign-in, naming the account only when what was typed could be a username.</summary>
    internal static void RecordFailedSignIn(ServerAudit audit, UserStore users, string? userName, string? address)
    {
        var known = users.FindByName(userName);
        var (target, why) = known switch
        {
            { Disabled: true }      => (known.UserName, "the account is disabled"),
            { PasswordHash: null }  => (known.UserName, "the account signs in only through single sign-on"),
            not null                => (known.UserName, "wrong password"),
            _ when UserStore.LooksLikeName(userName) => (userName!.Trim().ToLowerInvariant(), "no such account"),
            _                       => ((string?)null, "no such account (what was typed isn't a username, so it isn't recorded)"),
        };
        audit.Record(AuditEvents.Auth, AuditEvents.SignInFailed, AuditActor.Visitor("password", address), target, why, outcome: "failed");
    }

    private static string LoginUrl(string error, string? returnUrl) =>
        $"/login?error={Uri.EscapeDataString(error)}&returnUrl={Uri.EscapeDataString(SafeReturn(returnUrl))}";

    /// <summary>Only same-site paths, so a crafted link can't bounce a fresh sign-in to another site.</summary>
    internal static string SafeReturn(string? returnUrl) =>
        returnUrl is { Length: > 0 } && returnUrl[0] == '/' && !returnUrl.StartsWith("//") && !returnUrl.StartsWith("/\\")
            ? returnUrl
            : "/";
}
