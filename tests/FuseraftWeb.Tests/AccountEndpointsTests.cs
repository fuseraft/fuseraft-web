using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class AccountEndpointsTests : IDisposable
{
    private readonly Accounts _accounts = new();

    static AccountEndpointsTests() => PasswordHashing.Iterations = 1_000;

    public void Dispose() => _accounts.Dispose();

    private ServerAuditEntry Failed(string? typed)
    {
        AccountEndpoints.RecordFailedSignIn(_accounts.Audit, _accounts.Store, typed, "198.51.100.1");
        return _accounts.Audit.Read()[^1];
    }

    [Fact]
    public void A_failed_sign_in_says_why_and_where_from()
    {
        var bob = _accounts.Add("bob");
        _accounts.Store.SetPassword(bob.Id, "correct horse battery", AuditActor.System);

        var wrong = Failed("Bob");
        Assert.Equal(("signInFailed", "failed", "bob", "wrong password"), (wrong.Event, wrong.Outcome, wrong.Target, wrong.Detail));
        Assert.Equal(("anonymous", "password", "198.51.100.1"), (wrong.Actor, wrong.Via, wrong.Address));

        Assert.Equal(("mallory", "no such account"), (Failed("mallory").Target, Failed("mallory").Detail));
        Assert.Contains("single sign-on", Failed("alice").Detail);

        _accounts.Store.Update(bob.Id, u => u.Disabled = true, AuditActor.System);
        Assert.Equal("the account is disabled", Failed("bob").Detail);
    }

    [Fact]
    public void What_was_typed_isnt_recorded_unless_it_could_be_a_username()
    {
        const string marker = "Hunter2!Secret-Marker";

        var entry = Failed(marker);

        Assert.Null(entry.Target);
        Assert.Contains("isn't a username", entry.Detail);
        Assert.DoesNotContain(marker, File.ReadAllText(_accounts.Audit.Path), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Passwords_never_reach_the_log()
    {
        const string first = "first-MARKER-password", second = "second-MARKER-password";
        var carol = _accounts.Store.Create("carol", first, isAdmin: false, AuditActor.System);
        _accounts.Store.SetPassword(carol.Id, second, AuditActor.System);
        Failed("carol");

        var log = File.ReadAllText(_accounts.Audit.Path);
        Assert.DoesNotContain("MARKER", log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_accounts.Store.Find(carol.Id)!.PasswordHash!, log);
        Assert.Contains("passwordChanged", log);
    }
}
