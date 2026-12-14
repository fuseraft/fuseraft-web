using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Audit;

namespace fuseraft.Web.Services.Users;

/// <summary>
/// Two-step sign-in: a password sign-in that also takes a code from an authenticator app, or a recovery code. Between
/// the password and the code, the browser holds only a short-lived, encrypted note of whose sign-in it is.
/// </summary>
public sealed class TwoStepService(UserStore users, IDataProtectionProvider protection, IOptions<AuthOptions> auth, ServerAudit audit,
    TimeProvider? clock = null)
{
    public const string PendingCookie = "fuseraft-web-signin";
    public const string Issuer        = "fuseraft";
    public const int    RecoveryCodeCount = 10;
    internal const int  MaxWrongCodes = 5;
    internal static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(10);
    internal static readonly TimeSpan LockTime        = TimeSpan.FromMinutes(15);

    private const string RecoveryAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly IDataProtector _secrets = protection.CreateProtector("fuseraft-web.two-step.secret");
    private readonly ITimeLimitedDataProtector _pending = protection.CreateProtector("fuseraft-web.two-step.pending").ToTimeLimitedDataProtector();
    private readonly Lock _lock = new();
    private readonly Dictionary<string, (int Wrong, DateTimeOffset LockedUntil)> _wrong = [];

    private DateTimeOffset Now => _clock.GetUtcNow();

    public TwoStepPolicy Policy => auth.Value.RequireTwoStep;

    /// <summary>Whether this account's password sign-ins must take a code. Single sign-on is the provider's to secure.</summary>
    public bool IsRequired(WebUser user) =>
        Policy == TwoStepPolicy.Everyone || (Policy == TwoStepPolicy.Admins && user.IsAdmin);

    /// <summary>Whether a password sign-in to this account stops for a code, or to set up an authenticator first.</summary>
    public bool NeedsSecondStep(WebUser user) => user.TwoStep is not null || IsRequired(user);

    /// <summary>The address and grouped secret to show while setting up, and the QR code that carries them.</summary>
    public static string SetupUri(WebUser user, string secret) => Totp.Uri(Issuer, user.UserName, secret);

    /// <summary>Turns two-step sign-in on with <paramref name="secret"/>, if <paramref name="code"/> came from it. Ends the account's other sign-ins.</summary>
    public bool Enable(WebUser user, string secret, string? code, AuditActor by)
    {
        if (Totp.Match(secret, code, Now, lastUsed: 0) is not { } step) return false;
        users.Update(user.Id, u => u.TwoStep = new TwoStep { Secret = _secrets.Protect(secret), LastStep = step }, by, signOut: true);
        return true;
    }

    /// <summary>New recovery codes, replacing any left. Only their hashes are kept, so they're shown this once.</summary>
    public IReadOnlyList<string> NewRecoveryCodes(WebUser user, AuditActor by)
    {
        var codes = Enumerable.Range(0, RecoveryCodeCount).Select(_ => NewRecoveryCode()).ToList();
        users.Update(user.Id, u =>
        {
            if (u.TwoStep is null) throw new InvalidOperationException("Two-step sign-in isn't on.");
            u.TwoStep.RecoveryCodes = [.. codes.Select(HashRecoveryCode)];
        }, by);
        audit.Record(AuditEvents.User, AuditEvents.RecoveryCodesMade, by, user.UserName, $"{codes.Count} codes; the old ones stop working");
        return codes;
    }

    public enum Outcome { Code, RecoveryCode, Wrong, Locked }

    /// <summary>
    /// Checks a code from the authenticator, or a recovery code, which is then used up. After <see cref="MaxWrongCodes"/>
    /// wrong ones in a row the account takes no codes for <see cref="LockTime"/>, so six digits can't be guessed.
    /// </summary>
    public Outcome Check(WebUser user, string? typed)
    {
        if (user.TwoStep is not { } twoStep) return Outcome.Wrong;
        lock (_lock)
            if (_wrong.TryGetValue(user.Id, out var w) && w.LockedUntil > Now) return Outcome.Locked;

        var outcome = Outcome.Wrong;
        if (Totp.Normalize(typed) is not null)
        {
            if (Totp.Match(_secrets.Unprotect(twoStep.Secret), typed, Now, twoStep.LastStep) is { } step)
                users.Update(user.Id, u =>
                {
                    // Two sign-ins racing with the same code: only the first gets it.
                    if (u.TwoStep is { } t && step > t.LastStep) { t.LastStep = step; outcome = Outcome.Code; }
                }, AuditActor.System);
        }
        else if (HashRecoveryCode(typed ?? "") is var hash && hash.Length > 0)
        {
            users.Update(user.Id, u =>
            {
                if (u.TwoStep is { } t && t.RecoveryCodes.FirstOrDefault(h => FixedEquals(h, hash)) is { } match)
                {
                    t.RecoveryCodes.Remove(match);
                    outcome = Outcome.RecoveryCode;
                }
            }, AuditActor.System);
        }

        lock (_lock)
        {
            if (outcome != Outcome.Wrong) { _wrong.Remove(user.Id); return outcome; }
            _wrong.TryGetValue(user.Id, out var w);
            if (w.Wrong + 1 < MaxWrongCodes) { _wrong[user.Id] = (w.Wrong + 1, default); return Outcome.Wrong; }
            _wrong[user.Id] = (0, Now + LockTime);
            return Outcome.Locked;
        }
    }

    /// <summary>Turns two-step sign-in off, given a current code or a recovery code. Refused where it's required.</summary>
    public string? Disable(WebUser user, string? typed, AuditActor by)
    {
        if (IsRequired(user)) return "This server requires two-step sign-in for your account.";
        switch (Check(user, typed))
        {
            case Outcome.Locked: return "Too many wrong codes. Try again in 15 minutes.";
            case Outcome.Wrong:  return "That code is wrong or already used.";
        }
        users.Update(user.Id, u => u.TwoStep = null, by);
        return null;
    }

    /// <summary>A password sign-in waiting for its second step: whose it is, and the secret being set up if there's none yet.</summary>
    public sealed record Pending(string UserId, string Stamp, string? SetupSecret, string ReturnUrl);

    public void StartPending(HttpContext http, WebUser user, string returnUrl)
    {
        var pending = new Pending(user.Id, user.SecurityStamp, user.TwoStep is null ? Totp.NewSecret() : null, returnUrl);
        http.Response.Cookies.Append(PendingCookie, _pending.Protect(JsonSerializer.Serialize(pending), PendingLifetime), new CookieOptions
        {
            HttpOnly = true,
            Secure   = http.Request.IsHttps,
            SameSite = SameSiteMode.Strict,
            MaxAge   = PendingLifetime,
            IsEssential = true,
        });
    }

    /// <summary>The sign-in this browser is part way through, if it's still current: the account exists, is enabled and wasn't re-stamped.</summary>
    public (Pending, WebUser)? ReadPending(HttpContext http)
    {
        if (http.Request.Cookies[PendingCookie] is not { Length: > 0 } token) return null;
        Pending? pending;
        try { pending = JsonSerializer.Deserialize<Pending>(_pending.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { return null; }
        return pending is not null && users.Find(pending.UserId) is { Disabled: false } user && user.SecurityStamp == pending.Stamp
            ? (pending, user)
            : null;
    }

    public static void EndPending(HttpContext http) => http.Response.Cookies.Delete(PendingCookie);

    private static string NewRecoveryCode()
    {
        var chars = RandomNumberGenerator.GetItems<char>(RecoveryAlphabet, 10);
        return $"{new string(chars[..5])}-{new string(chars[5..])}";
    }

    internal static string HashRecoveryCode(string code)
    {
        var normalized = new string(code.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return normalized.Length == 10 ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))) : "";
    }

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
}
