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
    private InviteStore NewStore() => new(FilePath) { Now = () => _now };

    private static WebUser Account(string name) => new() { Id = name, UserName = name, Home = "/h/" + name };

    [Fact]
    public void ACode_WorksAsManyTimesAsItAllows_ThenNoMore()
    {
        var store = NewStore();
        var (_, code) = store.Create(2, null, "friends", "admin");

        store.Redeem(code, () => Account("bob"));
        store.Redeem(code.ToUpperInvariant(), () => Account("carol"));

        Assert.False(store.IsValid(code));
        Assert.Contains("used up", Assert.Throws<ArgumentException>(() => store.Redeem(code, () => Account("dave"))).Message);
        var invite = Assert.Single(store.All);
        Assert.Equal(2, invite.Uses);
        Assert.Equal(["bob", "carol"], invite.UsedBy);
    }

    [Fact]
    public void AFailedSignUp_DoesNotUseTheCode()
    {
        var store = NewStore();
        var (_, code) = store.Create(1, null, null, null);

        Assert.Throws<ArgumentException>(() => store.Redeem(code, () => throw new ArgumentException("weak password")));

        Assert.True(store.IsValid(code));
    }

    [Fact]
    public void ACode_Expires()
    {
        var store = NewStore();
        var (_, code) = store.Create(5, TimeSpan.FromDays(1), null, null);

        _now = _now.AddDays(2);

        Assert.False(store.IsValid(code));
    }

    [Fact]
    public void WrongAndRevokedCodes_DoNotWork()
    {
        var store = NewStore();
        var (invite, code) = store.Create(1, null, null, null);

        Assert.False(store.IsValid("aaaa-bbbb-cccc-dddd"));
        Assert.False(store.IsValid(""));
        store.Revoke(invite.Id);
        Assert.False(store.IsValid(code));
    }

    [Fact]
    public void OnlyAHashIsKept_AndInvitesSurviveARestart()
    {
        var (_, code) = NewStore().Create(1, null, "for bob", null);

        Assert.DoesNotContain(code, File.ReadAllText(FilePath));
        Assert.True(NewStore().IsValid(code));
        Assert.Equal("for bob", Assert.Single(NewStore().All).Note);
    }

    [Fact]
    public void Create_RefusesSillyUseCounts()
    {
        Assert.Throws<ArgumentException>(() => NewStore().Create(0, null, null, null));
    }
}
