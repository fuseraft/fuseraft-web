using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Authorization;
using fuseraft.Web.Services.Audit;

namespace fuseraft.Web.Services.Users;

/// <summary>The signed-in account of this request or Blazor circuit.</summary>
public sealed class CurrentUser(AuthenticationStateProvider auth, IHttpContextAccessor http, UserStore users, TwoStepService twoStep)
{
    private WebUser? _user;
    private string?  _stamp;
    private string?  _address;
    private bool     _missingSecondStep;

    /// <summary>The signed-in account, as the audit log names it, with the address this circuit or request came from.</summary>
    public AuditActor Actor => AuditActor.Of(User, "web", _address ??= AuditActor.AddressOf(http.HttpContext));

    /// <summary>
    /// The signed-in account. Every page requires one, so its absence is a bug, not a state to handle. A circuit
    /// outlives its cookie check, so an account disabled or signed out meanwhile stops working here too.
    /// </summary>
    public WebUser User
    {
        get
        {
            if (_user is null) Resolve();
            if (_user is not { Disabled: false } || _user.SecurityStamp != _stamp || users.Find(_user.Id) is null ||
                (_missingSecondStep && twoStep.IsRequired(_user)))
                throw new UnauthorizedAccessException("You're signed out. Reload the page to sign in again.");
            return _user;
        }
    }

    /// <summary>
    /// Keeps this circuit signed in after it changed the account's stamp itself (turning on two-step sign-in), so it can
    /// finish showing what it was showing. Other sign-ins, and this browser's next page load, still end.
    /// </summary>
    public void KeepAfterRestamp()
    {
        if (_user is not null && users.Find(_user.Id) is { } fresh) _stamp = fresh.SecurityStamp;
    }

    private void Resolve()
    {
        // The circuit's state is set before any component runs, so this task is already complete there.
        var state     = auth.GetAuthenticationStateAsync();
        var principal = state.IsCompletedSuccessfully ? state.Result.User : http.HttpContext?.User;
        _user  = users.Find(principal?.FindFirstValue(ClaimTypes.NameIdentifier));
        _stamp = principal?.FindFirstValue(UserClaims.Stamp);
        _missingSecondStep = principal is not null && UserClaims.MissingSecondStep(principal);
    }
}

public static class UserClaims
{
    public const string Stamp     = "fuseraft:stamp";
    public const string AdminRole = "admin";
    /// <summary>How a password sign-in's second step was taken: <c>code</c> or <c>recovery</c>.</summary>
    public const string SecondStep = "fuseraft:second-step";

    public static ClaimsPrincipal Principal(WebUser user, string method, string? secondStep = null)
    {
        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, user.Id),
            new(ClaimTypes.Name, user.UserName),
            new(Stamp, user.SecurityStamp),
            new(ClaimTypes.AuthenticationMethod, method),
        ];
        if (user.IsAdmin) claims.Add(new Claim(ClaimTypes.Role, AdminRole));
        if (secondStep is not null) claims.Add(new Claim(SecondStep, secondStep));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    }

    /// <summary>A password sign-in that took no second step, which an account that now requires one can't keep.</summary>
    public static bool MissingSecondStep(ClaimsPrincipal principal) =>
        principal.FindFirstValue(ClaimTypes.AuthenticationMethod) == "password" && principal.FindFirstValue(SecondStep) is null;

    /// <summary>
    /// Ends a cookie whose account is gone, disabled or re-stamped, or that skipped a second step the account now requires
    /// (an admin made an admin, say), and refreshes its role when an admin changed it, so revoking access takes effect on
    /// the next request rather than when the cookie expires.
    /// </summary>
    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var users   = context.HttpContext.RequestServices.GetRequiredService<UserStore>();
        var twoStep = context.HttpContext.RequestServices.GetRequiredService<TwoStepService>();
        var user    = users.Find(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier));
        if (user is not { Disabled: false } || user.SecurityStamp != context.Principal?.FindFirstValue(Stamp) ||
            (MissingSecondStep(context.Principal) && twoStep.IsRequired(user)))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }
        if (user.IsAdmin != context.Principal!.IsInRole(AdminRole))
        {
            context.ReplacePrincipal(Principal(user, context.Principal.FindFirstValue(ClaimTypes.AuthenticationMethod) ?? "password",
                context.Principal.FindFirstValue(SecondStep)));
            context.ShouldRenew = true;
        }
    }
}
