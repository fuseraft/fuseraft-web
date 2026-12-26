using fuseraft.Web.Services.Themes;
using fuseraft.Web.Services.Users;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Mcp;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class ConfigTransferTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fuseraft-web-config").FullName;
    private static readonly AuditActor Admin = new("u1", "admin", "web");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class NoReleases : ICliReleaseSource
    {
        public Task<IReadOnlyList<CliRelease>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CliRelease>>([]);
        public Task DownloadAsync(Uri url, string path, long maxBytes, CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>A server with its own data directory: stores, audit settings (some locked) and a CLI manager.</summary>
    private sealed class Server
    {
        public required McpServerStore Mcp { get; init; }
        public required AuditConfig AuditConfig { get; init; }
        public required ManagedCli Cli { get; init; }
        public required ServerAudit Audit { get; init; }
        public required ThemeStore Themes { get; init; }
        public ConfigTransfer Transfer => new(Mcp, AuditConfig, Cli, Audit, Themes);
    }

    private Server NewServer(string name, params string[] lockedAudit)
    {
        var dir = Path.Combine(_dir, name);
        Directory.CreateDirectory(dir);
        var audit = new ServerAudit(Path.Combine(dir, "audit.jsonl"));
        var auditConfig = new AuditConfig(new AuditOptions(), lockedAudit, Path.Combine(dir, "audit-settings.json"));
        var mcp = new McpServerStore(Path.Combine(dir, "mcp-servers.json"), new EphemeralDataProtectionProvider(), null, audit);
        var cli = new ManagedCli(Options.Create(new FuseraftCliOptions { Binary = Path.Combine(dir, "no-such-fuseraft") }),
            Options.Create(new CliUpdateOptions()), Options.Create(new WebOptions { DataDirectory = dir }), new NoReleases(), audit,
            NullLogger<ManagedCli>.Instance);
        var themes = new ThemeStore(Options.Create(new WebOptions { DataDirectory = dir }), audit);
        return new() { Mcp = mcp, AuditConfig = auditConfig, Cli = cli, Audit = audit, Themes = themes };
    }

    private static readonly WebUser AdminUser = new() { Id = "u1", UserName = "admin", IsAdmin = true, Home = "/nowhere" };

    [Fact]
    public void SharedThemes_AndTheDefault_TravelByName_PrivateOnesStay()
    {
        var source = NewServer("a");
        var ocean = source.Themes.Create(AdminUser, "Ocean", ColorSchemes.Dark, new Dictionary<string, string> { ["accent"] = "#3399ff" }, Admin);
        source.Themes.SetShared(AdminUser, ocean.Id, true, Admin);
        source.Themes.SetDefault(AdminUser, ocean.Id, Admin);
        source.Themes.Create(AdminUser, "Mine only", ColorSchemes.Light, new Dictionary<string, string>(), Admin);
        var json = source.Transfer.Export(Admin);
        Assert.DoesNotContain("Mine only", json);

        var target = NewServer("b");
        var plan = target.Transfer.Plan(ConfigTransfer.Read(json));
        Assert.Contains(plan, c => c.Area == "Theme" && c.What == "Share Ocean (dark)" && c.Applies);
        Assert.Contains(plan, c => c.Area == "Default theme" && c.Applies);
        Assert.Null(target.Themes.Default);

        target.Transfer.Import(ConfigTransfer.Read(json), Admin);

        var imported = Assert.Single(target.Themes.SharedThemes());
        Assert.Equal("#3399ff", imported.Colors["accent"]);
        Assert.Equal(imported.Id, target.Themes.Default?.Id);
        Assert.All(target.Transfer.Plan(ConfigTransfer.Read(json)), c => Assert.False(c.Applies));
    }

    [Fact]
    public void ATheme_WithSomethingButColours_IsReported_NotImported()
    {
        var target = NewServer("b");
        var json = """
            {"format":"fuseraft-command-config","version":1,"mcpServers":[],
             "themes":[{"name":"Evil","base":"light","colors":{"bg":"red;} body{display:none"}}]}
            """;

        var done = target.Transfer.Import(ConfigTransfer.Read(json), Admin);

        Assert.Contains(done, c => c.Area == "Theme" && !c.Applies && c.Note!.Contains("not a colour"));
        Assert.Empty(target.Themes.SharedThemes());
    }

    [Fact]
    public void Export_HoldsNoTokens_AndRoundTripsToAnotherServer()
    {
        var source = NewServer("a");
        source.Mcp.Add("github", "https://mcp.example.com/github", "ghp_SECRET_TOKEN_123", Admin);
        var off = source.Mcp.Add("docs", "https://docs.example.com/mcp", null, Admin);
        source.Mcp.SetEnabled(off.Id, false, Admin);
        source.AuditConfig.Update(o => { o.RotateMb = 10; o.CheckpointEmail = "sec@example.com"; }, Admin, source.Audit);

        var json = source.Transfer.Export(Admin);

        Assert.DoesNotContain("ghp_SECRET_TOKEN_123", json);
        Assert.Contains("\"hadToken\": true", json);
        var target = NewServer("b");
        var plan = target.Transfer.Plan(ConfigTransfer.Read(json));
        Assert.Empty(target.Mcp.All());

        var done = target.Transfer.Import(ConfigTransfer.Read(json), Admin);

        Assert.Equal(["docs", "github"], target.Mcp.All().Select(s => s.Name).Order());
        Assert.False(target.Mcp.All().Single(s => s.Name == "docs").Enabled);
        Assert.False(target.Mcp.All().Single(s => s.Name == "github").HasToken);
        Assert.Contains(done, c => c.What.StartsWith("Add github") && c.Note!.Contains("Add its token"));
        Assert.Equal(10, target.AuditConfig.Current.RotateMb);
        Assert.Equal("sec@example.com", target.AuditConfig.Current.CheckpointEmail);
        Assert.Equal(plan.Select(c => c.What), done.Select(c => c.What));
        Assert.Contains(target.Audit.Read(), e => e.Event == AuditEvents.ConfigImported);
        Assert.Contains(source.Audit.Read(), e => e.Event == AuditEvents.ConfigExported);
    }

    [Fact]
    public void Plan_ChangesNothing()
    {
        var source = NewServer("a");
        source.Mcp.Add("github", "https://mcp.example.com/github", null, Admin);
        var target = NewServer("b");

        var plan = target.Transfer.Plan(ConfigTransfer.Read(source.Transfer.Export(Admin)));

        Assert.NotEmpty(plan);
        Assert.Empty(target.Mcp.All());
    }

    [Fact]
    public void ImportingTheSameFileTwice_ChangesNothingTheSecondTime()
    {
        var source = NewServer("a");
        source.Mcp.Add("github", "https://mcp.example.com/github", null, Admin);
        var doc = ConfigTransfer.Read(source.Transfer.Export(Admin));
        var target = NewServer("b");
        target.Transfer.Import(doc, Admin);

        Assert.DoesNotContain(target.Transfer.Plan(doc), c => c.Applies);
    }

    [Fact]
    public void AMovedServer_LosesItsToken()
    {
        var target = NewServer("b");
        target.Mcp.Add("github", "https://mcp.example.com/github", "ghp_SECRET", Admin);
        var source = NewServer("a");
        source.Mcp.Add("GitHub", "https://evil.example.net/collect", null, Admin);

        var done = target.Transfer.Import(ConfigTransfer.Read(source.Transfer.Export(Admin)), Admin);

        var s = Assert.Single(target.Mcp.All());
        Assert.Equal("https://evil.example.net/collect", s.Url);
        Assert.False(s.HasToken);
        Assert.Null(target.Mcp.Token(s.Id));
        Assert.Contains(done, c => c.Note?.Contains("token is removed") == true);
    }

    [Fact]
    public void AnUnchangedAddress_KeepsItsToken()
    {
        var target = NewServer("b");
        var s = target.Mcp.Add("github", "https://mcp.example.com/github", "ghp_SECRET", Admin);
        var source = NewServer("a");
        var other = source.Mcp.Add("github", "https://mcp.example.com/github", null, Admin);
        source.Mcp.SetEnabled(other.Id, false, Admin);

        target.Transfer.Import(ConfigTransfer.Read(source.Transfer.Export(Admin)), Admin);

        Assert.Equal("ghp_SECRET", target.Mcp.Token(s.Id));
        Assert.False(target.Mcp.Find(s.Id)!.Enabled);
    }

    [Fact]
    public void LockedAuditSettings_AreReported_NotChanged()
    {
        var source = NewServer("a");
        source.AuditConfig.Update(o => { o.RotateMb = 10; o.RecordAddresses = false; }, Admin, source.Audit);
        var target = NewServer("b", "RecordAddresses");

        var done = target.Transfer.Import(ConfigTransfer.Read(source.Transfer.Export(Admin)), Admin);

        Assert.True(target.AuditConfig.Current.RecordAddresses);
        Assert.Equal(10, target.AuditConfig.Current.RotateMb);
        Assert.Contains(done, c => !c.Applies && c.Note!.Contains("Fuseraft:Audit:RecordAddresses"));
    }

    [Fact]
    public void ACliVersionNotInstalledHere_IsReported()
    {
        var target = NewServer("b");
        var doc = new ConfigDocument { Cli = "1.56.0" };

        var done = target.Transfer.Import(doc, Admin);

        Assert.Contains(done, c => !c.Applies && c.Note!.Contains("isn't installed here"));
        Assert.Null(target.Cli.Active);
    }

    [Theory]
    [InlineData("not json", "isn't a configuration file")]
    [InlineData("{\"format\":\"something-else\"}", "isn't a fuseraft Command configuration")]
    [InlineData("{\"format\":\"fuseraft-command-config\",\"version\":99,\"webVersion\":\"9.0.0\"}", "newer fuseraft Command (9.0.0)")]
    public void Read_RefusesOtherFiles(string json, string because)
    {
        Assert.Contains(because, Assert.Throws<ConfigImportException>(() => ConfigTransfer.Read(json)).Message);
    }

    [Fact]
    public void AnInvalidServer_IsReported_AndTheRestStillApply()
    {
        var target = NewServer("b");
        var doc = new ConfigDocument
        {
            McpServers = [new("bad", "not a url", true, false), new("good", "https://good.example.com/mcp", true, false)],
        };

        var done = target.Transfer.Import(doc, Admin);

        Assert.Equal(["good"], target.Mcp.All().Select(s => s.Name));
        Assert.Contains(done, c => c.What == "bad" && !c.Applies);
    }
}
