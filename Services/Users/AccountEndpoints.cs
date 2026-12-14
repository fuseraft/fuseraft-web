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

        account.MapPost("/login", async (HttpContext http, UserStore users, ServerAudit audit, IOptions<AuthOptions> auth, TwoStepService twoStep,
            [FromForm] string? userName, [FromForm] string? password, [FromForm] string? returnUrl) =>
        {
            if (!auth.Value.LocalAccounts)
                return Results.Redirect(LoginUrl("Password sign-in is turned off.", returnUrl));
            if (users.CheckPassword(userName, password) is not { } user)
            {
                RecordFailedSignIn(audit, users, userName, AuditActor.AddressOf(http));
                return Results.Redirect(LoginUrl("Wrong username or password.", returnUrl));
            }
            return await PasswordAcceptedAsync(http, user, audit, twoStep, returnUrl);
        }).AllowAnonymous().RequireRateLimiting("sign-in");

        account.MapPost("/code", async (HttpContext http, ServerAudit audit, TwoStepService twoStep, [FromForm] string? code) =>
        {
            if (twoStep.ReadPending(http) is not ({ } pending, { } user))
                return Results.Redirect(LoginUrl("That sign-in took too long. Sign in again.", null));
            var address = AuditActor.AddressOf(http);
            string Back(string error) => $"/login/code?error={Uri.EscapeDataString(error)}";

            if (pending.SetupSecret is { } secret)
            {
                if (!twoStep.Enable(user, secret, code, AuditActor.Of(user, "password", address)))
                    return Results.Redirect(Back("That code didn't match. Check the app shows fuseraft, and that your phone's clock is right."));
                TwoStepService.EndPending(http);
                await SignInAsync(http, user, "password", audit, "code");
                return Results.LocalRedirect("/account?twostep=new");
            }

            var outcome = twoStep.Check(user, code);
            if (outcome is TwoStepService.Outcome.Wrong or TwoStepService.Outcome.Locked)
            {
                var locked = outcome == TwoStepService.Outcome.Locked;
                audit.Record(AuditEvents.Auth, AuditEvents.SignInFailed, AuditActor.Visitor("password", address), user.UserName,
                    locked ? "too many wrong two-step codes; codes refused for 15 minutes" : "wrong two-step code", outcome: "failed");
                return Results.Redirect(Back(locked ? "Too many wrong codes. Try again in 15 minutes." : "That code is wrong or already used."));
            }
            TwoStepService.EndPending(http);
            await SignInAsync(http, user, "password", audit, outcome == TwoStepService.Outcome.Code ? "code" : "recovery");
            return Results.LocalRedirect(outcome == TwoStepService.Outcome.RecoveryCode && user.TwoStep?.RecoveryCodes.Count <= 2
                ? "/account?twostep=low" : SafeReturn(pending.ReturnUrl));
        }).AllowAnonymous().RequireRateLimiting("sign-in");

        account.MapPost("/setup", async (HttpContext http, UserStore users, ServerAudit audit, TwoStepService twoStep, [FromForm] string? code,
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
            return await PasswordAcceptedAsync(http, user, audit, twoStep, "/");
        }).AllowAnonymous().RequireRateLimiting("sign-in");

        account.MapPost("/signup", async (HttpContext http, UserStore users, InviteStore invites, ServerAudit audit, IOptions<AuthOptions> auth, TwoStepService twoStep,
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
            return await PasswordAcceptedAsync(http, user, audit, twoStep, "/");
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

    /// <summary>After a right password: signs in, or goes on to the code (or to setting up an authenticator) when the account needs one.</summary>
    private static async Task<IResult> PasswordAcceptedAsync(HttpContext http, WebUser user, ServerAudit audit, TwoStepService twoStep, string? returnUrl)
    {
        if (twoStep.NeedsSecondStep(user))
        {
            twoStep.StartPending(http, user, SafeReturn(returnUrl));
            return Results.LocalRedirect("/login/code");
        }
        await SignInAsync(http, user, "password", audit);
        return Results.LocalRedirect(SafeReturn(returnUrl));
    }

    private static Task SignInAsync(HttpContext http, WebUser user, string method, ServerAudit audit, string? secondStep = null)
    {
        audit.Record(AuditEvents.Auth, AuditEvents.SignIn, AuditActor.Of(user, method, AuditActor.AddressOf(http)), user.UserName,
            secondStep switch { "code" => "with a two-step code", "recovery" => $"with a recovery code; {user.TwoStep?.RecoveryCodes.Count ?? 0} left", _ => null });
        return http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, UserClaims.Principal(user, method, secondStep));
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
