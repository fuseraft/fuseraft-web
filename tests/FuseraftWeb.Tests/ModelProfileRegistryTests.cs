using fuseraft.Web.Services.Audit;
using Microsoft.Extensions.Options;
using fuseraft.Web.Models;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Sandbox;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class ModelProfileRegistryTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("fw-profiles-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_data, recursive: true); } catch { }
    }

    private ModelProfileRegistry Registry(bool sandboxed) => new(
        new Sandbox(Options.Create(new SandboxOptions { Enabled = sandboxed })),
        Options.Create(new WebOptions { DataDirectory = _data })) { UseKeychain = false };

    private WebUser User(bool admin = false) => new()
    {
        Id = "bob1", UserName = "bob", IsAdmin = admin, Home = Path.Combine(_data, "homes", "bob1"),
    };

    [Fact]
    public async Task ASandboxedAccount_KeepsProfilesAndKeysOutOfItsHome()
    {
        if (OperatingSystem.IsWindows()) return;
        var bob = User();

        await Registry(sandboxed: true).For(bob).SaveAsync(new ModelProfile { Id = "p1", Name = "Claude" }, "sk-bob", AuditActor.System);

        Assert.False(File.Exists(Path.Combine(bob.Home, "model-profiles.json")));
        Assert.False(Directory.Exists(Path.Combine(bob.Home, "profile-keys")));
        Assert.True(File.Exists(Path.Combine(_data, "profiles", "bob1", "model-profiles.json")));
        Assert.Equal("sk-bob", (await Registry(sandboxed: true).For(bob).KeyEnvironmentAsync())["FUSERAFT_PROFILE_p1_KEY"]);
    }

    [Fact]
    public async Task ProfilesFromBeforeTheSandbox_MoveOut_ButNotThroughLinks()
    {
        if (OperatingSystem.IsWindows()) return;
        var bob = User();
        await Registry(sandboxed: false).For(bob).SaveAsync(new ModelProfile { Id = "p1", Name = "Claude" }, "sk-bob", AuditActor.System);
        var planted = Path.Combine(_data, "planted.json");
        File.WriteAllText(planted, "[]");
        File.Move(Path.Combine(bob.Home, "profile-keys", "p1"), Path.Combine(_data, "p1-key"));
        File.CreateSymbolicLink(Path.Combine(bob.Home, "profile-keys", "p1"), planted);

        var moved = Registry(sandboxed: true).For(bob);

        Assert.Single(await moved.ListAsync());
        Assert.False(await moved.HasKeyAsync("p1"));
        Assert.True(File.Exists(planted));
    }

    [Fact]
    public async Task AnAdmin_KeepsProfilesInTheirHome()
    {
        var admin = User(admin: true);

        await Registry(sandboxed: true).For(admin).SaveAsync(new ModelProfile { Id = "p1", Name = "Claude" }, null, AuditActor.System);

        Assert.True(File.Exists(Path.Combine(admin.Home, "model-profiles.json")));
    }

    [Fact]
    public async Task Saves_and_deletes_are_recorded_and_the_key_never_is()
    {
        var audit    = new ServerAudit(Path.Combine(_data, "audit.jsonl"));
        var registry = new ModelProfileRegistry(new Sandbox(Options.Create(new SandboxOptions())),
            Options.Create(new WebOptions { DataDirectory = _data }), audit) { UseKeychain = false };
        var profiles = registry.For(User());
        var by       = new AuditActor("bob1", "bob", "web");

        await profiles.SaveAsync(new ModelProfile { Id = "p1", Name = "Claude", Provider = "anthropic", ModelId = "claude-sonnet-5-5" }, "sk-MARKER", by);
        await profiles.SaveAsync(new ModelProfile { Id = "p1", Name = "Claude", Provider = "anthropic", ModelId = "claude-opus-5-5" }, null, by);
        await profiles.DeleteAsync("p1", by);
        await profiles.DeleteAsync("p1", by);

        var entries = audit.Read();
        Assert.Equal(["modelProfileSaved", "modelProfileSaved", "modelProfileDeleted"], entries.Select(e => e.Event));
        Assert.Equal("anthropic claude-sonnet-5-5, a key", entries[0].Detail);
        Assert.Equal("anthropic claude-opus-5-5, the key kept", entries[1].Detail);
        Assert.All(entries, e => Assert.Equal(("bob", "Claude"), (e.Actor, e.Target)));
        Assert.DoesNotContain("MARKER", File.ReadAllText(audit.Path));
    }
}
