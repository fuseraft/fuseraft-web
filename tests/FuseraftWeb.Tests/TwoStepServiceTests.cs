using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class TwoStepServiceTests : IDisposable
{
    private readonly Accounts _accounts = new();
    private readonly Clock _clock = new(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
    private readonly IDataProtectionProvider _protection = new EphemeralDataProtectionProvider();

    static TwoStepServiceTests() => PasswordHashing.Iterations = 1_000;

    public void Dispose() => _accounts.Dispose();

    private TwoStepService Service(TwoStepPolicy policy = TwoStepPolicy.None) =>
        new(_accounts.Store, _protection, Options.Create(new AuthOptions { RequireTwoStep = policy }), _accounts.Audit, _clock);

    private string Now(string secret) => Totp.Code(secret, Totp.StepAt(_clock.GetUtcNow()));

    private (WebUser User, string Secret) Enrolled(TwoStepService service, string name = "bob")
    {
        var user   = _accounts.Store.Create(name, "correct horse battery", isAdmin: false, AuditActor.System);
        var secret = Totp.NewSecret();
        Assert.True(service.Enable(user, secret, Now(secret), AuditActor.System));
        _clock.Advance(TimeSpan.FromSeconds(Totp.StepSeconds));
        return (user, secret);
    }

    [Fact]
    public void Turning_it_on_needs_a_code_from_the_secret_and_ends_other_sign_ins()
    {
        var service = Service();
        var bob     = _accounts.Store.Create("bob", "correct horse battery", isAdmin: false, AuditActor.System);
        var stamp   = bob.SecurityStamp;
        var secret  = Totp.NewSecret();

        Assert.False(service.Enable(bob, secret, "000000", AuditActor.System));
        Assert.Null(bob.TwoStep);
        Assert.True(service.Enable(bob, secret, Now(secret), AuditActor.System));

        Assert.NotNull(bob.TwoStep);
        Assert.NotEqual(stamp, bob.SecurityStamp);
        Assert.DoesNotContain(secret, File.ReadAllText(Path.Combine(_accounts.Store.DataDirectory, "users.json")));
        Assert.Equal(AuditEvents.TwoStepEnabled, _accounts.Audit.Read()[^1].Event);
    }

    [Fact]
    public void A_code_works_once()
    {
        var service = Service();
        var (bob, secret) = Enrolled(service);
        var code = Now(secret);

        Assert.Equal(TwoStepService.Outcome.Code, service.Check(bob, code));
        Assert.Equal(TwoStepService.Outcome.Wrong, service.Check(bob, code));
    }

    [Fact]
    public void A_recovery_code_works_once_and_the_new_set_replaces_the_old()
    {
        var service = Service();
        var (bob, _) = Enrolled(service);
        var first = service.NewRecoveryCodes(bob, AuditActor.System);

        Assert.Equal(TwoStepService.RecoveryCodeCount, first.Distinct().Count());
        Assert.Equal(TwoStepService.Outcome.RecoveryCode, service.Check(bob, first[0].ToUpperInvariant().Replace("-", " ")));
        Assert.Equal(TwoStepService.Outcome.Wrong, service.Check(bob, first[0]));
        Assert.Equal(TwoStepService.RecoveryCodeCount - 1, bob.TwoStep!.RecoveryCodes.Count);

        var second = service.NewRecoveryCodes(bob, AuditActor.System);
        Assert.Equal(TwoStepService.Outcome.Wrong, service.Check(bob, first[1]));
        Assert.Equal(TwoStepService.Outcome.RecoveryCode, service.Check(bob, second[1]));

        var log = File.ReadAllText(_accounts.Audit.Path);
        Assert.All(first.Concat(second), c => Assert.DoesNotContain(c, log));
        Assert.Contains(AuditEvents.RecoveryCodesMade, log);
    }

    [Fact]
    public void Wrong_codes_lock_the_account_for_a_while()
    {
        var service = Service();
        var (bob, secret) = Enrolled(service);

        for (var i = 1; i < TwoStepService.MaxWrongCodes; i++)
            Assert.Equal(TwoStepService.Outcome.Wrong, service.Check(bob, "000000"));
        Assert.Equal(TwoStepService.Outcome.Locked, service.Check(bob, "000000"));
        Assert.Equal(TwoStepService.Outcome.Locked, service.Check(bob, Now(secret)));

        _clock.Advance(TwoStepService.LockTime);
        Assert.Equal(TwoStepService.Outcome.Code, service.Check(bob, Now(secret)));
    }

    [Fact]
    public void A_right_code_clears_the_wrong_ones()
    {
        var service = Service();
        var (bob, secret) = Enrolled(service);

        for (var i = 1; i < TwoStepService.MaxWrongCodes; i++) service.Check(bob, "000000");
        Assert.Equal(TwoStepService.Outcome.Code, service.Check(bob, Now(secret)));
        Assert.Equal(TwoStepService.Outcome.Wrong, service.Check(bob, "000000"));
    }

    [Fact]
    public void The_policy_says_whose_password_sign_ins_need_it()
    {
        var bob   = _accounts.Store.Create("bob", "correct horse battery", isAdmin: false, AuditActor.System);
        var admin = _accounts.Alice;

        Assert.False(Service().IsRequired(admin));
        Assert.True(Service(TwoStepPolicy.Admins).IsRequired(admin));
        Assert.False(Service(TwoStepPolicy.Admins).IsRequired(bob));
        Assert.True(Service(TwoStepPolicy.Everyone).NeedsSecondStep(bob));
        Assert.False(Service().NeedsSecondStep(bob));
    }

    [Fact]
    public void Turning_it_off_needs_a_code_and_is_refused_where_required()
    {
        var (bob, secret) = Enrolled(Service());
        _clock.Advance(TimeSpan.FromSeconds(Totp.StepSeconds));

        Assert.Contains("requires", Service(TwoStepPolicy.Everyone).Disable(bob, Now(secret), AuditActor.System));
        Assert.Contains("wrong", Service().Disable(bob, "000000", AuditActor.System));
        Assert.Null(Service().Disable(bob, Now(secret), AuditActor.System));
        Assert.Null(bob.TwoStep);
        Assert.Equal(AuditEvents.TwoStepRemoved, _accounts.Audit.Read()[^1].Event);
    }

    [Fact]
    public void An_admin_reset_turns_it_off_and_ends_sign_ins()
    {
        var (bob, _) = Enrolled(Service());
        var stamp = bob.SecurityStamp;
        var output = new StringWriter();

        Assert.Equal(0, UsersCommand.Execute(_accounts.Store, ["reset-two-step", "bob"], output));

        Assert.Null(bob.TwoStep);
        Assert.NotEqual(stamp, bob.SecurityStamp);
        Assert.Equal(("twoStepRemoved", "cli"), (_accounts.Audit.Read()[^1].Event, _accounts.Audit.Read()[^1].Via));
    }

    [Fact]
    public void The_pending_sign_in_is_encrypted_and_ends_with_the_accounts_stamp()
    {
        var service = Service(TwoStepPolicy.Everyone);
        var bob     = _accounts.Store.Create("bob", "correct horse battery", isAdmin: false, AuditActor.System);
        var started = new DefaultHttpContext();
        service.StartPending(started, bob, "/sessions");

        var cookie = started.Response.Headers.SetCookie.ToString();
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        var token = cookie.Split(';')[0].Split('=', 2)[1];
        Assert.DoesNotContain(bob.Id, token);

        HttpContext Returning(string value)
        {
            var http = new DefaultHttpContext();
            http.Request.Headers.Cookie = $"{TwoStepService.PendingCookie}={value}";
            return http;
        }

        var (pending, user) = service.ReadPending(Returning(token))!.Value;
        Assert.Equal((bob.Id, "/sessions"), (user.Id, pending.ReturnUrl));
        Assert.NotNull(pending.SetupSecret);

        Assert.Null(service.ReadPending(Returning(token[..^4] + "AAAA")));
        _accounts.Store.SetPassword(bob.Id, "another long password", AuditActor.System);
        Assert.Null(service.ReadPending(Returning(token)));
    }

    [Fact]
    public void A_password_sign_in_without_a_second_step_is_marked()
    {
        var bob = _accounts.Store.Create("bob", "correct horse battery", isAdmin: false, AuditActor.System);

        Assert.True(UserClaims.MissingSecondStep(UserClaims.Principal(bob, "password")));
        Assert.False(UserClaims.MissingSecondStep(UserClaims.Principal(bob, "password", "code")));
        Assert.False(UserClaims.MissingSecondStep(UserClaims.Principal(bob, "oidc")));
        Assert.Equal("recovery", UserClaims.Principal(bob, "password", "recovery").FindFirstValue(UserClaims.SecondStep));
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
