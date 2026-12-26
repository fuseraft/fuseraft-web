using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class ManagedCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fuseraft-web-cli").FullName;
    private readonly FakeReleases _releases = new();
    private readonly FuseraftCliOptions _cliOptions;
    private readonly CliUpdateOptions _updates = new();
    private readonly ServerAudit _audit;
    private static readonly AuditActor Admin = new("u1", "admin", "web");

    public ManagedCliTests()
    {
        var bundled = Path.Combine(_dir, "bundled-fuseraft");
        File.WriteAllText(bundled, "fuseraft 1.55.2+abc");
        _cliOptions = new() { Binary = bundled };
        _audit = new ServerAudit(Path.Combine(_dir, "audit.jsonl"));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>Real downloads, checksums, extraction and state; the signature check and running the binary are faked unless asked.</summary>
    private sealed class TestCli(IOptions<FuseraftCliOptions> cli, IOptions<CliUpdateOptions> o, IOptions<WebOptions> w,
        ICliReleaseSource r, ServerAudit a) : ManagedCli(cli, o, w, r, a, NullLogger<ManagedCli>.Instance)
    {
        public bool RealSignature { get; init; }
        public string? ProtocolProblem { get; set; }
        public override string? Rid => "linux-x64";

        // The test binaries are text files holding what --version would print.
        protected override Task<CliInfo> VersionOfAsync(string path) => Task.FromResult(SystemInfo.Parse(path, File.ReadAllText(path)));

        protected override Task CheckProtocolAsync(string exe, string staging, CancellationToken ct) =>
            ProtocolProblem is { } p ? throw new CliUpdateException(p) : Task.CompletedTask;

        // Test releases can't carry a real signature; the tests that check signatures use the real one.
        protected override void CheckSignature(Version version, byte[] sums, string bundle)
        {
            if (RealSignature) base.CheckSignature(version, sums, bundle);
        }
    }

    private sealed class FakeReleases : ICliReleaseSource
    {
        public List<CliRelease> Releases { get; } = [];
        public Dictionary<Uri, byte[]> Files { get; } = [];
        public List<Uri> Downloaded { get; } = [];

        public Task<IReadOnlyList<CliRelease>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CliRelease>>(Releases);

        public async Task DownloadAsync(Uri url, string path, long maxBytes, CancellationToken ct = default)
        {
            Downloaded.Add(url);
            if (Files[url].Length > maxBytes) throw new CliUpdateException("too large");
            await File.WriteAllBytesAsync(path, Files[url], ct);
        }
    }

    private TestCli Cli(bool realSignature = false) => new(Options.Create(_cliOptions), Options.Create(_updates),
        Options.Create(new WebOptions { DataDirectory = _dir }), _releases, _audit) { RealSignature = realSignature };

    private static byte[] TarGz(params (string Name, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gz))
            foreach (var (name, content) in entries)
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)) });
        return ms.ToArray();
    }

    /// <summary>Publishes a release whose archive holds a fuseraft that reports <paramref name="reports"/>.</summary>
    private void Publish(string version, string? reports = null, byte[]? archive = null, bool listInSums = true)
    {
        var v = Version.Parse(version);
        var name = CliRelease.ArchiveName(v, "linux-x64");
        archive ??= TarGz(("fuseraft", $"fuseraft {reports ?? version}+deadbeef"), ("README.md", "hi"));
        var sums = listInSums ? $"{Convert.ToHexStringLower(SHA256.HashData(archive))}  {name}\n" : "";
        var baseUrl = $"https://example.test/v{version}/";
        var assets = new Dictionary<string, Uri>
        {
            [name] = new(baseUrl + name),
            ["SHA256SUMS"] = new(baseUrl + "SHA256SUMS"),
            ["SHA256SUMS.sigstore.json"] = new(baseUrl + "SHA256SUMS.sigstore.json"),
        };
        _releases.Files[assets[name]] = archive;
        _releases.Files[assets["SHA256SUMS"]] = Encoding.UTF8.GetBytes(sums);
        _releases.Files[assets["SHA256SUMS.sigstore.json"]] = Encoding.UTF8.GetBytes("{}");
        _releases.Releases.Add(new(v, DateTimeOffset.UtcNow, null, assets));
    }

    private async Task<TestCli> ReadyAsync(bool realSignature = false)
    {
        var cli = Cli(realSignature);
        await cli.InitializeAsync();
        return cli;
    }

    [Fact]
    public async Task Install_ChecksAndUsesTheNewVersion()
    {
        Publish("1.56.0");
        var cli = await ReadyAsync();

        await cli.InstallAsync(new Version(1, 56, 0), Admin);

        var exe = Path.Combine(_dir, "cli", "1.56.0", "fuseraft");
        Assert.True(File.Exists(exe));
        Assert.Equal(new Version(1, 56, 0), cli.Active);
        Assert.Equal(exe, _cliOptions.Effective);
        Assert.Null(cli.Previous);
        Assert.False(File.Exists(Path.Combine(_dir, "cli", "1.56.0", "README.md")));
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(_dir, "cli"), ".staging-*"));
        Assert.Contains(_audit.Read(), e => e.Event == AuditEvents.CliInstalled && e.Target == "fuseraft 1.56.0");
        Assert.Contains(_audit.Read(), e => e.Event == AuditEvents.CliSwitched && e.Target == "fuseraft 1.56.0");
    }

    [Fact]
    public async Task TheChoice_SurvivesARestart()
    {
        Publish("1.56.0");
        var cli = await ReadyAsync();
        await cli.InstallAsync(new Version(1, 56, 0), Admin);
        _cliOptions.Managed = null;

        var restarted = Cli();
        await restarted.InitializeAsync();

        Assert.Equal(new Version(1, 56, 0), restarted.Active);
        Assert.EndsWith(Path.Combine("1.56.0", "fuseraft"), _cliOptions.Effective);
    }

    [Fact]
    public async Task OlderThanTheBundledCli_IsRefused()
    {
        Publish("1.55.1");
        var cli = await ReadyAsync();

        var ex = await Assert.ThrowsAsync<CliUpdateException>(() => cli.InstallAsync(new Version(1, 55, 1), Admin));

        Assert.Contains("older than the bundled CLI 1.55.2", ex.Message);
        Assert.Empty(await cli.AvailableAsync());
    }

    [Fact]
    public async Task Available_ListsOnlyVersionsNotOlderThanTheBundledOne()
    {
        Publish("1.55.1");
        Publish("1.55.2");
        Publish("1.56.0");
        var cli = await ReadyAsync();

        Assert.Equal(["1.55.2", "1.56.0"], (await cli.AvailableAsync()).Select(r => r.Version.ToString()).Order());
    }

    [Fact]
    public async Task UpdatesOff_RefusesEverything()
    {
        Publish("1.56.0");
        _updates.Updates = false;
        var cli = await ReadyAsync();

        var ex = await Assert.ThrowsAsync<CliUpdateException>(() => cli.InstallAsync(new Version(1, 56, 0), Admin));

        Assert.Contains("turned off", ex.Message);
        Assert.Contains("turned off", Assert.Throws<CliUpdateException>(() => cli.Use(null, Admin)).Message);
    }

    [Fact]
    public async Task AnArchiveThatDoesntMatchTheChecksums_IsRefused_AndLeavesNothing()
    {
        Publish("1.56.0");
        var url = _releases.Releases[0].Assets[CliRelease.ArchiveName(new Version(1, 56, 0), "linux-x64")];
        _releases.Files[url] = TarGz(("fuseraft", "fuseraft 1.56.0 (tampered)"));
        var cli = await ReadyAsync();

        var ex = await Assert.ThrowsAsync<CliUpdateException>(() => cli.InstallAsync(new Version(1, 56, 0), Admin));

        Assert.Contains("doesn't match its signed checksum", ex.Message);
        Assert.Null(cli.Active);
        Assert.Equal(_cliOptions.Binary, _cliOptions.Effective);
        Assert.Empty(cli.Installed());
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(_dir, "cli")));
        Assert.Contains(_audit.Read(), e => e.Event == AuditEvents.CliInstallFailed && e.Outcome == "failed");
    }

    [Fact]
    public async Task ArchiveNotInTheChecksums_IsRefused()
    {
        Publish("1.56.0", listInSums: false);
        var cli = await ReadyAsync();

        var ex = await Assert.ThrowsAsync<CliUpdateException>(() => cli.InstallAsync(new Version(1, 56, 0), Admin));

        Assert.Contains("doesn't list", ex.Message);
    }

    [Fact]
    public async Task ABinaryReportingAnotherVersion_IsRefused()
    {
        Publish("1.56.0", reports: "1.55.9");
        var cli = await ReadyAsync();

        var ex = await Assert.ThrowsAsync<CliUpdateException>(() => cli.InstallAsync(new Version(1, 56, 0), Admin));

        Assert.Contains("says it's 1.55.9, not 1.56.0", ex.Message);
        Assert.Empty(cli.Installed());
    }

    [Fact]
    public async Task AProtocolMismatch_IsRefused()
    {
        Publish("2.0.0");
        var cli = await ReadyAsync();
        cli.ProtocolProblem = "speaks protocol version 2";

        var ex = await Assert.ThrowsAsync<CliUpdateException>(() => cli.InstallAsync(new Version(2, 0, 0), Admin));

        Assert.Contains("protocol version 2", ex.Message);
        Assert.Empty(cli.Installed());
    }

    [Fact]
    public async Task TheRealSignature_IsChecked_BeforeTheArchiveIsDownloaded()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "TestData", "cli-1.55.2");
        Publish("1.55.2");
        var assets = _releases.Releases[0].Assets;
        _releases.Files[assets["SHA256SUMS"]] = File.ReadAllBytes(Path.Combine(data, "SHA256SUMS"));
        _releases.Files[assets["SHA256SUMS.sigstore.json"]] = File.ReadAllBytes(Path.Combine(data, "SHA256SUMS.sigstore.json"));
        File.WriteAllText(_cliOptions.Binary, "fuseraft 1.55.0");
        var cli = await ReadyAsync(realSignature: true);

        // The genuine signature passes; the fake archive then fails the genuine checksum.
        var ex = await Assert.ThrowsAsync<CliUpdateException>(() => cli.InstallAsync(new Version(1, 55, 2), Admin));
        Assert.Contains("doesn't match its signed checksum", ex.Message);

        // A forged SHA256SUMS fails the signature, and the archive is never fetched.
        _releases.Files[assets["SHA256SUMS"]] = Encoding.UTF8.GetBytes("0000  fuseraft-1.55.2-linux-x64.tar.gz\n");
        _releases.Downloaded.Clear();
        ex = await Assert.ThrowsAsync<CliUpdateException>(() => cli.InstallAsync(new Version(1, 55, 2), Admin));
        Assert.Contains("signature doesn't check out", ex.Message);
        Assert.DoesNotContain(assets[CliRelease.ArchiveName(new Version(1, 55, 2), "linux-x64")], _releases.Downloaded);
    }

    [Fact]
    public async Task Switching_GoesBackAndForth_AndOnlyUnusedVersionsCanBeRemoved()
    {
        Publish("1.56.0");
        Publish("1.57.0");
        var cli = await ReadyAsync();
        await cli.InstallAsync(new Version(1, 56, 0), Admin);
        await cli.InstallAsync(new Version(1, 57, 0), Admin);
        Assert.Equal(new Version(1, 56, 0), cli.Previous);

        cli.Use(cli.Previous, Admin);
        Assert.Equal(new Version(1, 56, 0), cli.Active);
        Assert.Equal(new Version(1, 57, 0), cli.Previous);

        cli.Use(null, Admin);
        Assert.Null(cli.Active);
        Assert.Equal(_cliOptions.Binary, _cliOptions.Effective);

        cli.Use(new Version(1, 57, 0), Admin);
        Assert.Contains("in use", Assert.Throws<CliUpdateException>(() => cli.Remove(new Version(1, 57, 0), Admin)).Message);
        cli.Remove(new Version(1, 56, 0), Admin);
        Assert.Equal(["1.57.0"], cli.Installed().Select(i => i.Version.ToString()));
        Assert.Contains(_audit.Read(), e => e.Event == AuditEvents.CliRemoved);
    }

    [Fact]
    public async Task AlreadyInstalled_IsntInstalledTwice()
    {
        Publish("1.56.0");
        var cli = await ReadyAsync();
        await cli.InstallAsync(new Version(1, 56, 0), Admin);

        var ex = await Assert.ThrowsAsync<CliUpdateException>(() => cli.InstallAsync(new Version(1, 56, 0), Admin));

        Assert.Contains("already installed", ex.Message);
    }

    [Fact]
    public async Task ANewerBundledCli_TakesOverFromAnOlderManagedOne()
    {
        Publish("1.56.0");
        var cli = await ReadyAsync();
        await cli.InstallAsync(new Version(1, 56, 0), Admin);
        File.WriteAllText(_cliOptions.Binary, "fuseraft 1.57.0");
        _cliOptions.Managed = null;

        var restarted = Cli();
        await restarted.InitializeAsync();

        Assert.Null(restarted.Active);
        Assert.Equal(_cliOptions.Binary, _cliOptions.Effective);
        Assert.Contains(_audit.Read(), e => e.Event == AuditEvents.CliSwitched && e.Detail == "the bundled CLI 1.57.0 is newer");
    }

    [Fact]
    public async Task AManagedCliThatWasDeleted_FallsBackToTheBundledOne()
    {
        Publish("1.56.0");
        var cli = await ReadyAsync();
        await cli.InstallAsync(new Version(1, 56, 0), Admin);
        Directory.Delete(Path.Combine(_dir, "cli", "1.56.0"), recursive: true);
        _cliOptions.Managed = null;

        var restarted = Cli();
        await restarted.InitializeAsync();

        Assert.Null(restarted.Active);
        Assert.Equal(_cliOptions.Binary, _cliOptions.Effective);
    }

    [Fact]
    public async Task UpdatesTurnedOffLater_RunTheBundledCli()
    {
        Publish("1.56.0");
        var cli = await ReadyAsync();
        await cli.InstallAsync(new Version(1, 56, 0), Admin);
        _cliOptions.Managed = null;
        _updates.Updates = false;

        await Cli().InitializeAsync();

        Assert.Equal(_cliOptions.Binary, _cliOptions.Effective);
    }

    [Fact]
    public async Task UploadedFiles_AreCheckedTheSameWay()
    {
        Publish("1.56.0");
        var r = _releases.Releases[0];
        var name = CliRelease.ArchiveName(r.Version, "linux-x64");
        var cli = await ReadyAsync();

        await cli.InstallUploadedAsync(name, new MemoryStream(_releases.Files[r.Assets[name]]),
            new MemoryStream(_releases.Files[r.Assets["SHA256SUMS"]]), new MemoryStream(Encoding.UTF8.GetBytes("{}")), Admin);

        Assert.Equal(new Version(1, 56, 0), cli.Active);
        Assert.Empty(_releases.Downloaded);
    }

    [Theory]
    [InlineData("fuseraft-1.56.0-osx-arm64.tar.gz")]
    [InlineData("fuseraft-1.56.0-linux-x64.zip")]
    [InlineData("evil.tar.gz")]
    [InlineData("fuseraft-1.56-linux-x64.tar.gz")]
    public void AnotherPlatformsOrUnnamedArchive_IsRefused(string name)
    {
        Assert.Contains("isn't a fuseraft CLI archive", Assert.Throws<CliUpdateException>(() => ManagedCli.VersionFromArchiveName(name, "linux-x64")).Message);
    }

    [Fact]
    public void VersionFromArchiveName_ReadsTheVersion()
    {
        Assert.Equal(new Version(1, 56, 0), ManagedCli.VersionFromArchiveName("/tmp/x/fuseraft-1.56.0-linux-x64.tar.gz", "linux-x64"));
        Assert.Equal(new Version(1, 56, 0), ManagedCli.VersionFromArchiveName("fuseraft-1.56.0-win-x64.zip", "win-x64"));
    }

    [Fact]
    public void ChecksumFor_ReadsSha256sumOutput()
    {
        var hash = new string('a', 64);
        var sums = Encoding.UTF8.GetBytes($"{new string('b', 64)}  other.tar.gz\n{hash} *fuseraft-1.56.0-linux-x64.tar.gz\n");

        Assert.Equal(hash, ManagedCli.ChecksumFor(sums, "fuseraft-1.56.0-linux-x64.tar.gz"));
        Assert.Null(ManagedCli.ChecksumFor(sums, "fuseraft-1.56.0-osx-x64.tar.gz"));
    }

    [Fact]
    public void Extract_WritesOnlyTheTopLevelExecutable_AndNeverFollowsEntryPaths()
    {
        var archive = Path.Combine(_dir, "a.tar.gz");
        File.WriteAllBytes(archive, TarGz(("../../escaped", "x"), ("sub/fuseraft", "nested"), ("./fuseraft", "fuseraft 1.0.0")));
        var target = Path.Combine(_dir, "out", "fuseraft");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        ManagedCli.Extract(archive, target);

        Assert.Equal("fuseraft 1.0.0", File.ReadAllText(target));
        Assert.False(File.Exists(Path.Combine(_dir, "..", "escaped")));
        Assert.Single(Directory.EnumerateFiles(Path.Combine(_dir, "out")));
        if (!OperatingSystem.IsWindows())
            Assert.True(File.GetUnixFileMode(target).HasFlag(UnixFileMode.UserExecute));
    }

    [Fact]
    public void Extract_AnArchiveWithoutTheExecutable_SaysSo()
    {
        var archive = Path.Combine(_dir, "a.tar.gz");
        File.WriteAllBytes(archive, TarGz(("README.md", "hi")));

        Assert.Contains("has no fuseraft", Assert.Throws<CliUpdateException>(() => ManagedCli.Extract(archive, Path.Combine(_dir, "fuseraft"))).Message);
    }
}
