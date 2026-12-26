using fuseraft.Web.Services.Audit;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class UserStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fuseraft-web-users").FullName;

    static UserStoreTests() => PasswordHashing.Iterations = 1_000;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private UserStore Store() => new(
        Options.Create(new WebOptions { DataDirectory = _dir }),
        Options.Create(new AuthOptions()), new ServerAudit(Path.Combine(_dir, "audit.jsonl")));

    [Fact]
    public void FirstAccount_IsAnAdminWithTheDefaultHome_AndEndsSetup()
    {
        var store = Store();
        Assert.NotNull(store.SetupCode);

        var first  = store.Create("Alice", "correct horse battery", isAdmin: false, AuditActor.System);
        var second = store.Create("bob", "correct horse battery", isAdmin: false, AuditActor.System);

        Assert.Equal("alice", first.UserName);
        Assert.True(first.IsAdmin);
        Assert.Equal(FuseraftHome.Root, first.Home);
        Assert.False(second.IsAdmin);
        Assert.Equal(Path.Combine(_dir, "homes", second.Id), second.Home);
        Assert.Equal([Path.Combine(_dir, "workspaces", "bob")], second.WorkspaceRoots);
        Assert.Null(store.SetupCode);
    }

    [Fact]
    public void ColorScheme_DefaultsToSystem_AndSurvivesAReload()
    {
        var store = Store();
        var user = store.Create("alice", "correct horse battery", isAdmin: true, AuditActor.System);
        Assert.Equal(ColorSchemes.System, user.ColorScheme);

        store.Update(user.Id, u => u.ColorScheme = ColorSchemes.Dark, AuditActor.System);

        Assert.Equal(ColorSchemes.Dark, Store().Find(user.Id)!.ColorScheme);
    }

    [Fact]
    public void ColorScheme_ChangedByAnotherStore_ReachesTheLoadedAccount()
    {
        var mine = Store();
        var user = mine.Create("alice", "correct horse battery", isAdmin: true, AuditActor.System);
        var loaded = mine.Find(user.Id)!;

        File.SetLastWriteTimeUtc(Path.Combine(_dir, "users.json"), DateTime.UtcNow.AddSeconds(-10));
        Store().Update(user.Id, u => u.ColorScheme = ColorSchemes.Light, AuditActor.System);

        Assert.Same(loaded, mine.Find(user.Id));
        Assert.Equal(ColorSchemes.Light, loaded.ColorScheme);
    }

    [Fact]
    public void ThemeChoice_AndPermission_ReachTheLoadedAccount_AndThePermissionIsAudited()
    {
        var mine = Store();
        var user = mine.Create("bob", "correct horse battery", isAdmin: false, AuditActor.System);
        var loaded = mine.Find(user.Id)!;

        File.SetLastWriteTimeUtc(Path.Combine(_dir, "users.json"), DateTime.UtcNow.AddSeconds(-10));
        Store().Update(user.Id, u => { u.ThemeId = "abc"; u.CanMakeThemes = true; }, AuditActor.System);

        Assert.Same(loaded, mine.Find(user.Id));
        Assert.Equal("abc", loaded.ThemeId);
        Assert.True(loaded.CanMakeThemes);
        Assert.Contains(AuditEvents.ThemesAllowed, File.ReadAllText(Path.Combine(_dir, "audit.jsonl")));
    }

    [Fact]
    public void Passwords_AreCheckedAndNeverStoredPlain()
    {
        var store = Store();
        store.Create("alice", "correct horse battery", isAdmin: true, AuditActor.System);

        Assert.NotNull(store.CheckPassword("ALICE", "correct horse battery"));
        Assert.Null(store.CheckPassword("alice", "wrong"));
        Assert.Null(store.CheckPassword("nobody", "correct horse battery"));
        Assert.DoesNotContain("correct horse", File.ReadAllText(Path.Combine(_dir, "users.json")));
        Assert.Throws<ArgumentException>(() => store.Create("bob", "short", isAdmin: false, AuditActor.System));
    }

    [Fact]
    public void DisabledAccount_CantSignIn()
    {
        var store = Store();
        store.Create("alice", "correct horse battery", isAdmin: true, AuditActor.System);
        var bob = store.Create("bob", "correct horse battery", isAdmin: false, AuditActor.System);

        store.Update(bob.Id, u => u.Disabled = true, AuditActor.System, signOut: true);

        Assert.Null(store.CheckPassword("bob", "correct horse battery"));
    }

    [Fact]
    public void LastAdmin_CantBeDemotedDisabledOrRemoved()
    {
        var store = Store();
        var alice = store.Create("alice", "correct horse battery", isAdmin: true, AuditActor.System);

        Assert.Throws<InvalidOperationException>(() => store.Update(alice.Id, u => u.IsAdmin = false, AuditActor.System));
        Assert.Throws<InvalidOperationException>(() => store.Update(alice.Id, u => u.Disabled = true, AuditActor.System));
        Assert.Throws<InvalidOperationException>(() => store.Delete(alice.Id, AuditActor.System));
        Assert.True(store.Find(alice.Id)!.IsAdmin);

        var bob = store.Create("bob", "correct horse battery", isAdmin: true, AuditActor.System);
        store.Update(alice.Id, u => u.IsAdmin = false, AuditActor.System);
        Assert.False(store.Find(alice.Id)!.IsAdmin);
        Assert.True(store.Find(bob.Id)!.IsAdmin);
    }

    [Fact]
    public void SetPassword_ChangesTheStamp()
    {
        var store = Store();
        var alice = store.Create("alice", "correct horse battery", isAdmin: true, AuditActor.System);
        var stamp = alice.SecurityStamp;

        store.SetPassword(alice.Id, "another long password", AuditActor.System);

        Assert.NotEqual(stamp, store.Find(alice.Id)!.SecurityStamp);
        Assert.NotNull(store.CheckPassword("alice", "another long password"));
    }

    [Fact]
    public void ChangesFromAnotherProcess_AreSeen_OnTheSameObjects()
    {
        var server = Store();
        var alice  = server.Create("alice", "correct horse battery", isAdmin: true, AuditActor.System);
        var bob    = server.Create("bob", "correct horse battery", isAdmin: false, AuditActor.System);

        // fuseraft-web users, run while the server is up
        var cli = Store();
        cli.Update(bob.Id, u => u.Disabled = true, AuditActor.System, signOut: true);
        File.SetLastWriteTimeUtc(Path.Combine(_dir, "users.json"), DateTime.UtcNow.AddSeconds(5));
        cli.Create("carol", "correct horse battery", isAdmin: false, AuditActor.System);

        var seenBob = server.Find(bob.Id)!;
        Assert.True(seenBob.Disabled);
        Assert.Same(bob, seenBob);
        Assert.NotNull(server.FindByName("carol"));
        Assert.Same(alice, server.Find(alice.Id));
    }

    [Fact]
    public void Names_AreValidated()
    {
        var store = Store();
        Assert.NotNull(store.ValidateNewName("../etc"));
        Assert.NotNull(store.ValidateNewName(""));
        Assert.Null(store.ValidateNewName("first.last"));
        store.Create("first.last", "correct horse battery", isAdmin: true, AuditActor.System);
        Assert.Contains("already", store.ValidateNewName("First.Last"));
    }

    [Fact]
    public void SetupCode_IsCheckedExactly()
    {
        var store = Store();
        Assert.True(store.CheckSetupCode(store.SetupCode));
        Assert.False(store.CheckSetupCode("nope"));
        Assert.False(store.CheckSetupCode(null));
    }

    [Fact]
    public void Commands_ManageAccounts()
    {
        var store = Store();
        var output = new StringWriter();
        string Pw(string _) => "correct horse battery";

        Assert.Equal(0, UsersCommand.Execute(store, ["add", "alice", "--admin"], output, Pw));
        Assert.Equal(0, UsersCommand.Execute(store, ["add", "bob"], output, Pw));
        Assert.Equal(0, UsersCommand.Execute(store, ["disable", "bob"], output, Pw));
        Assert.Equal(0, UsersCommand.Execute(store, ["admin", "bob", "on"], output, Pw));
        Assert.Equal(1, UsersCommand.Execute(store, ["frobnicate"], output, Pw));

        Assert.True(store.FindByName("bob") is { Disabled: true, IsAdmin: true });
        Assert.Throws<ArgumentException>(() => UsersCommand.Execute(store, ["add", "carol"], output, _ => "short"));
    }

    private ServerAudit Audit => new(Path.Combine(_dir, "audit.jsonl"));

    [Fact]
    public void Account_changes_are_recorded_with_who_made_them()
    {
        var store = Store();
        var admin = new AuditActor("x", "root", "web", "203.0.113.7");
        store.Create("alice", "correct horse battery", isAdmin: true, admin);
        var bob = store.Create("bob", "correct horse battery", isAdmin: false, admin, how: "invite abc");

        store.Update(bob.Id, u => { u.IsAdmin = true; u.Disabled = true; }, admin, signOut: true);
        store.SetPassword(bob.Id, "another long password", admin);
        store.Update(bob.Id, u => u.WorkspaceRoots = ["/srv/bob"], admin);
        store.Delete(bob.Id, admin);

        var entries = Audit.Read();
        Assert.Equal(
            ["userCreated", "userCreated", "adminGranted", "userDisabled", "passwordChanged", "workspaceRootsChanged", "userDeleted"],
            entries.Select(e => e.Event));
        Assert.All(entries, e => Assert.Equal(("root", "203.0.113.7"), (e.Actor, e.Address)));
        Assert.Equal("user, invite abc", entries[1].Detail);
        Assert.Equal("bob", entries[^1].Target);
        Assert.True(Audit.Verify().Intact);
    }

    [Fact]
    public void Preferences_and_unchanged_saves_record_nothing()
    {
        var store = Store();
        var alice = store.Create("alice", "correct horse battery", isAdmin: true, AuditActor.System);

        store.Update(alice.Id, u => u.EmailChoices.Results = false, AuditActor.System);
        store.Update(alice.Id, u => u.ScheduleAlerts["nightly"] = ScheduleAlert.Both, AuditActor.System);
        store.Update(alice.Id, u => u.IsAdmin = true, AuditActor.System);

        Assert.Equal(["userCreated"], Audit.Read().Select(e => e.Event));
    }

    [Fact]
    public void A_refused_change_records_nothing()
    {
        var store = Store();
        var alice = store.Create("alice", "correct horse battery", isAdmin: true, AuditActor.System);

        Assert.Throws<InvalidOperationException>(() => store.Update(alice.Id, u => u.IsAdmin = false, AuditActor.System));
        Assert.Throws<InvalidOperationException>(() => store.Delete(alice.Id, AuditActor.System));

        Assert.Equal(["userCreated"], Audit.Read().Select(e => e.Event));
    }

    [Fact]
    public void The_users_command_records_the_shell_account()
    {
        var store = Store();
        UsersCommand.Execute(store, ["add", "alice", "--admin"], new StringWriter(), _ => "correct horse battery");
        UsersCommand.Execute(store, ["add", "bob"], new StringWriter(), _ => "correct horse battery");
        UsersCommand.Execute(store, ["admin", "bob", "on"], new StringWriter());

        var entries = Audit.Read();
        Assert.Equal(["userCreated", "userCreated", "adminGranted"], entries.Select(e => e.Event));
        Assert.All(entries, e => Assert.Equal(("cli", Environment.UserName), (e.Via, e.Actor)));
    }

    [Fact]
    public void A_wrong_current_password_is_recorded_and_a_right_one_isnt()
    {
        var store = Store();
        var alice = store.Create("alice", "correct horse battery", isAdmin: true, AuditActor.System);

        Assert.False(store.CheckCurrentPassword(alice.Id, "MARKER guess", AuditActor.Of(alice, "web", "203.0.113.5")));
        Assert.True(store.CheckCurrentPassword(alice.Id, "correct horse battery", AuditActor.Of(alice, "web")));

        var failed = Audit.Read()[^1];
        Assert.Equal(("passwordChangeFailed", "failed", "203.0.113.5"), (failed.Event, failed.Outcome, failed.Address));
        Assert.DoesNotContain("MARKER", File.ReadAllText(Audit.Path));
    }
}
