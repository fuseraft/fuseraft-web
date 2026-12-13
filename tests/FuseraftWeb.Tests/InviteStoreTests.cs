using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class InviteStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fw-invites-").FullName;
    private DateTimeOffset _now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string FilePath => Path.Combine(_dir, "invites.json");
    private InviteStore NewStore() => new(FilePath, new ServerAudit(Path.Combine(_dir, "audit.jsonl"))) { Now = () => _now };

    private static WebUser Account(string name) => new() { Id = name, UserName = name, Home = "/h/" + name };

    [Fact]
    public void ACode_WorksAsManyTimesAsItAllows_ThenNoMore()
    {
        var store = NewStore();
        var (_, code) = store.Create(2, null, "friends", AuditActor.System);

        store.Redeem(code, _ => Account("bob"), AuditActor.System);
        store.Redeem(code.ToUpperInvariant(), _ => Account("carol"), AuditActor.System);

        Assert.False(store.IsValid(code));
        Assert.Contains("used up", Assert.Throws<ArgumentException>(() => store.Redeem(code, _ => Account("dave"), AuditActor.System)).Message);
        var invite = Assert.Single(store.All);
        Assert.Equal(2, invite.Uses);
        Assert.Equal(["bob", "carol"], invite.UsedBy);
    }

    [Fact]
    public void AFailedSignUp_DoesNotUseTheCode()
    {
        var store = NewStore();
        var (_, code) = store.Create(1, null, null, AuditActor.System);

        Assert.Throws<ArgumentException>(() => store.Redeem(code, _ => throw new ArgumentException("weak password"), AuditActor.System));

        Assert.True(store.IsValid(code));
    }

    [Fact]
    public void ACode_Expires()
    {
        var store = NewStore();
        var (_, code) = store.Create(5, TimeSpan.FromDays(1), null, AuditActor.System);

        _now = _now.AddDays(2);

        Assert.False(store.IsValid(code));
    }

    [Fact]
    public void WrongAndRevokedCodes_DoNotWork()
    {
        var store = NewStore();
        var (invite, code) = store.Create(1, null, null, AuditActor.System);

        Assert.False(store.IsValid("aaaa-bbbb-cccc-dddd"));
        Assert.False(store.IsValid(""));
        store.Revoke(invite.Id, AuditActor.System);
        Assert.False(store.IsValid(code));
    }

    [Fact]
    public void OnlyAHashIsKept_AndInvitesSurviveARestart()
    {
        var (_, code) = NewStore().Create(1, null, "for bob", AuditActor.System);

        Assert.DoesNotContain(code, File.ReadAllText(FilePath));
        Assert.True(NewStore().IsValid(code));
        Assert.Equal("for bob", Assert.Single(NewStore().All).Note);
    }

    [Fact]
    public void Create_RefusesSillyUseCounts()
    {
        Assert.Throws<ArgumentException>(() => NewStore().Create(0, null, null, AuditActor.System));
    }

    [Fact]
    public void Invites_are_recorded_by_id_and_the_code_never_is()
    {
        var store = NewStore();
        var admin = new AuditActor("x", "root", "web");
        var (invite, code) = store.Create(2, TimeSpan.FromDays(7), "for bob", admin);
        store.Redeem(code, _ => Account("bob"), AuditActor.Visitor("password", "198.51.100.1"));
        store.Revoke(invite.Id, admin);
        store.Revoke("no-such-invite", admin);

        var audit   = new ServerAudit(Path.Combine(_dir, "audit.jsonl"));
        var entries = audit.Read();
        Assert.Equal(["inviteCreated", "inviteRedeemed", "inviteRevoked"], entries.Select(e => e.Event));
        Assert.All(entries, e => Assert.Equal(invite.Id, e.Target));
        Assert.Contains("for bob", entries[0].Detail);
        Assert.Equal(("anonymous", "by bob, use 1 of 2"), (entries[1].Actor, entries[1].Detail));
        Assert.DoesNotContain(code, File.ReadAllText(Path.Combine(_dir, "audit.jsonl")), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(invite.CodeHash, File.ReadAllText(Path.Combine(_dir, "audit.jsonl")));
    }
}
