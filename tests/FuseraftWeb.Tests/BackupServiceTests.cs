using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Backups;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class BackupServiceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fuseraft-web-backup").FullName;
    private static readonly AuditActor Admin = new("u1", "admin", "web");
    private const string Pass = "correct horse battery";

    static BackupServiceTests()
    {
        BackupCrypto.Iterations = 1_000;
        PasswordHashing.Iterations = 1_000;
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class NoReleases : ICliReleaseSource
    {
        public Task<IReadOnlyList<CliRelease>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CliRelease>>([]);
        public Task DownloadAsync(Uri url, string path, long maxBytes, CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>A server with its own data directory and first-account home, both temporary.</summary>
    private (BackupService Backups, string Data, string FirstHome, ServerAudit Audit) Server(string name, IDataProtectionProvider? keys = null)
    {
        var data = Path.Combine(_dir, name, "data");
        var firstHome = Path.Combine(_dir, name, "home", ".fuseraft");
        Directory.CreateDirectory(data);
        var web = Options.Create(new WebOptions { DataDirectory = data });
        var audit = new ServerAudit(Path.Combine(data, "audit.jsonl"));
        var cli = new ManagedCli(Options.Create(new FuseraftCliOptions { Binary = Path.Combine(data, "none") }), Options.Create(new CliUpdateOptions()),
            web, new NoReleases(), audit, NullLogger<ManagedCli>.Instance);
        var users = new UserStore(web, Options.Create(new AuthOptions()), audit);
        var backups = new BackupService(web, Options.Create(new BackupOptions()), keys ?? new EphemeralDataProtectionProvider(), audit, cli, users,
            NullLogger<BackupService>.Instance) { FirstHome = firstHome, WebVersion = "0.24.0" };
        return (backups, data, firstHome, audit);
    }

    private static void Put(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>Fills a data directory as a running server would, with things that belong in a backup and things that don't.</summary>
    private static void Fill(string data, string firstHome)
    {
        Put(Path.Combine(data, "users.json"), JsonSerializer.Serialize(new[]
        {
            new { Id = "a1", UserName = "alice", Home = firstHome, WorkspaceRoots = Array.Empty<string>() },
            new { Id = "b2", UserName = "bob", Home = Path.Combine(data, "homes", "b2"), WorkspaceRoots = new[] { Path.Combine(data, "workspaces", "bob") } },
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Put(Path.Combine(data, "keys", "key-1.xml"), "<key/>");
        Put(Path.Combine(data, "homes", "b2", "settings.json"), "{\"bob\":true}");
        Put(Path.Combine(data, "crews.json"), "[]");
        Put(Path.Combine(data, "relays", "r1", "meta.json"), "running");
        Put(Path.Combine(data, "cli", "1.56.0", "fuseraft"), "binary");
        Put(Path.Combine(data, "workspaces", "bob", "code.cs"), "class C {}");
        Put(Path.Combine(data, "audit.jsonl.lock"), "");
        Put(Path.Combine(firstHome, "settings.json"), "{\"alice\":true}");
    }

    [Fact]
    public async Task ABackup_RestoresOntoAnotherServer_AtItsNextStart()
    {
        var (a, aData, aHome, _) = Server("a");
        Fill(aData, aHome);
        var made = await a.CreateAsync(Pass, includeWorkspaces: false, Admin);
        Assert.Equal(made.Name, Assert.Single(a.List()).Name);
        Assert.DoesNotContain("alice", Encoding.Latin1.GetString(File.ReadAllBytes(a.PathOf(made.Name)!)));

        var (b, bData, bHome, _) = Server("b");
        Put(Path.Combine(bData, "users.json"), "[]");
        Put(Path.Combine(bHome, "settings.json"), "{\"old\":true}");
        Directory.CreateDirectory(b.Folder);
        File.Copy(a.PathOf(made.Name)!, Path.Combine(b.Folder, made.Name));

        var manifest = await b.StageRestoreAsync(made.Name, Pass, Admin);

        Assert.Equal(aData, manifest.DataDirectory);
        Assert.NotNull(b.Pending());
        Assert.Equal("[]", File.ReadAllText(Path.Combine(bData, "users.json")));

        var said = BackupService.ApplyPendingRestore(bData, bHome, null);

        Assert.Contains("Restored the backup", said);
        Assert.Null(b.Pending());
        Assert.False(Directory.Exists(Path.Combine(bData, BackupService.StagingDir)));
        Assert.Equal("<key/>", File.ReadAllText(Path.Combine(bData, "keys", "key-1.xml")));
        Assert.Equal("{\"bob\":true}", File.ReadAllText(Path.Combine(bData, "homes", "b2", "settings.json")));
        Assert.Equal("{\"alice\":true}", File.ReadAllText(Path.Combine(bHome, "settings.json")));
        Assert.False(Directory.Exists(Path.Combine(bData, "relays")));
        Assert.False(Directory.Exists(Path.Combine(bData, "workspaces")));
        Assert.False(File.Exists(Path.Combine(bData, "cli", "1.56.0", "fuseraft")));

        // Accounts' paths moved from server a's directories to server b's.
        var users = JsonNode.Parse(File.ReadAllText(Path.Combine(bData, "users.json")))!.AsArray();
        Assert.Equal(bHome, users[0]!["home"]!.GetValue<string>());
        Assert.Equal(Path.Combine(bData, "homes", "b2"), users[1]!["home"]!.GetValue<string>());
        Assert.Equal(Path.Combine(bData, "workspaces", "bob"), users[1]!["workspaceRoots"]![0]!.GetValue<string>());

        // What it replaced is kept.
        var before = Assert.Single(Directory.GetDirectories(bData, BackupService.BeforeRestorePrefix + "*"));
        Assert.Equal("[]", File.ReadAllText(Path.Combine(before, "users.json")));
        Assert.Equal("{\"old\":true}", File.ReadAllText(Path.Combine(before, "first-home", "settings.json")));
        // The backup itself, in the backups folder, survives the swap.
        Assert.True(File.Exists(Path.Combine(b.Folder, made.Name)));
        // The restored log is server a's; the one b staged the restore in is kept with the rest it replaced.
        Assert.Contains(AuditEvents.RestoreStaged, File.ReadAllText(Path.Combine(before, "audit.jsonl")));
        var active = Path.Combine(bData, "audit.jsonl");
        Assert.False(File.Exists(active) && File.ReadAllText(active).Contains(AuditEvents.RestoreStaged));
    }

    [Fact]
    public async Task Workspaces_AreIncludedOnlyWhenAsked()
    {
        var (a, aData, aHome, _) = Server("a");
        Fill(aData, aHome);
        var made = await a.CreateAsync(Pass, includeWorkspaces: true, Admin);
        var staging = Path.Combine(_dir, "unpacked");

        BackupService.Unpack(a.PathOf(made.Name)!, Pass, staging);

        Assert.True(File.Exists(Path.Combine(staging, "data", "workspaces", "bob", "code.cs")));
        Assert.False(File.Exists(Path.Combine(staging, "data", "audit.jsonl.lock")));
        Assert.False(Directory.Exists(Path.Combine(staging, "data", "backups")));
    }

    [Fact]
    public async Task AnAuditLogMidWrite_IsCutToItsLastWholeLine()
    {
        var (a, aData, aHome, _) = Server("a");
        Fill(aData, aHome);
        Put(Path.Combine(aData, "audit-2026.jsonl"), "{\"a\":1}\n{\"b\":2}\n{\"c\":");
        var made = await a.CreateAsync(Pass, false, Admin);
        var staging = Path.Combine(_dir, "unpacked");

        BackupService.Unpack(a.PathOf(made.Name)!, Pass, staging);

        Assert.Equal("{\"a\":1}\n{\"b\":2}\n", File.ReadAllText(Path.Combine(staging, "data", "audit-2026.jsonl")));
    }

    [Fact]
    public async Task AWrongPassphrase_StagesNothing()
    {
        var (a, aData, aHome, _) = Server("a");
        Fill(aData, aHome);
        var made = await a.CreateAsync(Pass, false, Admin);

        var ex = await Assert.ThrowsAsync<BackupException>(() => a.StageRestoreAsync(made.Name, "another long passphrase", Admin));

        Assert.Contains("Wrong passphrase", ex.Message);
        Assert.Null(a.Pending());
        Assert.False(Directory.Exists(Path.Combine(aData, BackupService.StagingDir)));
    }

    /// <summary>Writes a backup by hand, for files a real server wouldn't make.</summary>
    private static void Forge(string path, BackupManifest manifest, params (string Name, string Content)[] files)
    {
        using var file = File.Create(path);
        using var sealing = BackupCrypto.Encrypt(file, Pass, manifest.WebVersion);
        using var gzip = new GZipStream(sealing, CompressionLevel.Fastest);
        using var tar = new TarWriter(gzip, TarEntryFormat.Pax);
        tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "manifest.json") { DataStream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(manifest)) });
        foreach (var (name, content) in files)
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)) });
    }

    [Fact]
    public async Task ABackupFromANewerServer_IsRefused()
    {
        var (a, _, _, _) = Server("a");
        Directory.CreateDirectory(a.Folder);
        Forge(Path.Combine(a.Folder, "future.fcbak"), new BackupManifest { WebVersion = "99.0.0" }, ("data/users.json", "[]"));

        var ex = await Assert.ThrowsAsync<BackupException>(() => a.StageRestoreAsync("future.fcbak", Pass, Admin));

        Assert.Contains("newer than this one", ex.Message);
        Assert.Null(a.Pending());
    }

    [Fact]
    public async Task AnEntryOutsideTheDataDirectory_IsRefused()
    {
        var (a, aData, _, _) = Server("a");
        Directory.CreateDirectory(a.Folder);
        Forge(Path.Combine(a.Folder, "evil.fcbak"), new BackupManifest { WebVersion = "0.1.0" }, ("data/../../../escaped.txt", "x"));

        var ex = await Assert.ThrowsAsync<BackupException>(() => a.StageRestoreAsync("evil.fcbak", Pass, Admin));

        Assert.Contains("outside the data directory", ex.Message);
        Assert.False(File.Exists(Path.Combine(aData, "..", "escaped.txt")));
        Assert.False(File.Exists(Path.GetFullPath(Path.Combine(aData, BackupService.StagingDir, "data", "../../../escaped.txt"))));
    }

    [Fact]
    public async Task CancelRestore_LeavesTheDataAlone()
    {
        var (a, aData, aHome, _) = Server("a");
        Fill(aData, aHome);
        var made = await a.CreateAsync(Pass, false, Admin);
        await a.StageRestoreAsync(made.Name, Pass, Admin);

        a.CancelRestore(Admin);

        Assert.Null(a.Pending());
        Assert.Null(BackupService.ApplyPendingRestore(aData, aHome, null));
        Assert.Empty(Directory.GetDirectories(aData, BackupService.BeforeRestorePrefix + "*"));
    }

    [Theory]
    [InlineData("../users.json")]
    [InlineData("x/../../y.fcbak")]
    [InlineData("users.json")]
    [InlineData("a b.fcbak")]
    [InlineData("")]
    public void PathOf_RefusesAnythingButABackupInTheFolder(string name)
    {
        Assert.Null(Server("a").Backups.PathOf(name));
    }

    [Fact]
    public async Task AWeakPassphrase_IsRefused()
    {
        var ex = await Assert.ThrowsAsync<BackupException>(() => Server("a").Backups.CreateAsync("short", false, Admin));

        Assert.Contains("at least 12 characters", ex.Message);
    }

    [Theory]
    [InlineData("2026-12-26T02:59:00Z", "2026-12-25T03:00:00Z")]
    [InlineData("2026-12-26T03:00:00Z", "2026-12-26T03:00:00Z")]
    [InlineData("2026-12-26T23:00:00Z", "2026-12-26T03:00:00Z")]
    public void Daily_IsDueOnceADayAtItsHour(string now, string slot)
    {
        var s = new BackupSchedule { Enabled = true, Hour = 3 };

        Assert.Equal(DateTimeOffset.Parse(slot), s.LastSlot(DateTimeOffset.Parse(now)));
    }

    [Theory]
    [InlineData("2026-12-26T12:00:00Z", "2026-12-20T03:00:00Z")]  // a Saturday: last Sunday
    [InlineData("2026-12-27T03:30:00Z", "2026-12-27T03:00:00Z")]  // Sunday after the hour
    [InlineData("2026-12-27T02:00:00Z", "2026-12-20T03:00:00Z")]  // Sunday before it
    public void Weekly_IsDueOnItsDay(string now, string slot)
    {
        var s = new BackupSchedule { Enabled = true, Frequency = BackupFrequency.Weekly, Day = DayOfWeek.Sunday, Hour = 3 };

        Assert.Equal(DateTimeOffset.Parse(slot), s.LastSlot(DateTimeOffset.Parse(now)));
    }

    [Fact]
    public void Due_OnlyWhenNoneRanSinceTheLastSlot()
    {
        var s = new BackupSchedule { Enabled = true, Hour = 3, LastRun = DateTimeOffset.Parse("2026-12-26T03:00:30Z") };

        Assert.False(s.Due(DateTimeOffset.Parse("2026-12-26T22:00:00Z")));
        Assert.True(s.Due(DateTimeOffset.Parse("2026-12-27T03:00:00Z")));
        Assert.False(new BackupSchedule { Enabled = false }.Due(DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Scheduled_MakesABackupWhenDue_AndKeepsTheNewest()
    {
        var (a, aData, aHome, aAudit) = Server("a");
        Fill(aData, aHome);
        a.SaveSchedule(new BackupSchedule { Enabled = true, Hour = 3, Keep = 2 }, Pass, Admin);
        var manual = await a.CreateAsync(Pass, false, Admin);

        var day = DateTimeOffset.Parse("2026-12-20T04:00:00Z");
        for (var i = 0; i < 3; i++)
        {
            await a.RunScheduleAsync(day.AddDays(i));
            await Task.Delay(1100); // backup names carry the second they were made
        }

        var files = a.List();
        Assert.Equal(2, files.Count(f => f.Scheduled));
        Assert.Contains(files, f => f.Name == manual.Name);
        Assert.Null(a.Schedule().LastError);
        Assert.Contains(aAudit.Read(), e => e.Event == AuditEvents.BackupDeleted && e.Detail == "keeping the newest 2");

        // A scheduled backup opens with the passphrase it was given.
        BackupService.Unpack(a.PathOf(files.First(f => f.Scheduled).Name)!, Pass, Path.Combine(_dir, "check"));
    }

    [Fact]
    public async Task Scheduled_WhoseSavedPassphraseCantBeRead_SaysWhy()
    {
        var (a, aData, aHome, _) = Server("a");
        Fill(aData, aHome);
        a.SaveSchedule(new BackupSchedule { Enabled = true, Hour = 3 }, Pass, Admin);

        // The same data directory, but the server's keys were replaced.
        var (again, _, _, _) = (Server("a").Backups, 0, 0, 0);
        await again.RunScheduleAsync(DateTimeOffset.Parse("2026-12-20T04:00:00Z"));

        Assert.Contains("can't be read", again.Schedule().LastError);
        Assert.Empty(again.List());
    }

    [Fact]
    public void Schedule_NeedsAPassphrase()
    {
        var ex = Assert.Throws<BackupException>(() => Server("a").Backups.SaveSchedule(new BackupSchedule { Enabled = true }, null, Admin));

        Assert.Contains("Set a passphrase", ex.Message);
    }
}
