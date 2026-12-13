using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class AuditConfigTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fw-audit-config").FullName;
    private static readonly AuditActor Admin = new("a1", "alice", "web", "203.0.113.7");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string SettingsPath => Path.Combine(_dir, "audit-settings.json");

    private AuditConfig Config(params (string Key, string Value)[] configured)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(configured.Select(c => KeyValuePair.Create<string, string?>("Fuseraft:Audit:" + c.Key, c.Value)))
            .Build();
        var web = config.GetSection("Fuseraft").Get<WebOptions>() ?? new WebOptions();
        web.DataDirectory = _dir;
        return AuditConfig.For(config, web);
    }

    [Fact]
    public void A_change_applies_at_once_is_saved_and_survives_a_restart()
    {
        var config = Config();
        var changed = 0;
        config.Changed += () => changed++;

        Assert.Null(config.Update(o => { o.CheckpointMinutes = 15; o.CheckpointEmail = "auditor@example.com"; }, Admin, null));

        Assert.Equal((15, "auditor@example.com"), (config.Current.CheckpointMinutes, config.Current.CheckpointEmail));
        Assert.Equal(1, changed);
        var restarted = Config();
        Assert.Equal((15, "auditor@example.com"), (restarted.Current.CheckpointMinutes, restarted.Current.CheckpointEmail));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(SettingsPath));
    }

    [Fact]
    public void A_value_in_the_configuration_wins_and_cant_be_changed_here()
    {
        Config().Update(o => o.CheckpointMinutes = 15, Admin, null);
        var config = Config(("CheckpointMinutes", "60"));

        Assert.True(config.IsLocked("CheckpointMinutes"));
        Assert.False(config.IsLocked("RotateMb"));
        Assert.Equal(60, config.Current.CheckpointMinutes);
        Assert.Contains("Fuseraft:Audit:CheckpointMinutes", config.Update(o => o.CheckpointMinutes = 0, Admin, null));
        Assert.Equal(60, config.Current.CheckpointMinutes);
        Assert.Null(config.Update(o => o.RotateMb = 10, Admin, null));
        Assert.Equal(10, config.Current.RotateMb);
    }

    [Fact]
    public void Each_change_is_recorded_with_what_it_was_and_what_it_became()
    {
        var config = Config();
        var log = new ServerAudit(Path.Combine(_dir, "audit.jsonl"), config: config);

        config.Update(o => { o.RecordAddresses = false; o.Forward = "stdout"; o.RotateMb = 20; }, Admin, log);
        config.Update(o => o.RotateMb = 20, Admin, log);

        var entry = Assert.Single(log.Read());
        Assert.Equal((AuditEvents.Audit, AuditEvents.SettingsChanged, "alice"), (entry.Category, entry.Event, entry.Actor));
        Assert.Equal("203.0.113.7", entry.Address);
        Assert.Equal("record addresses on → off; new file at (MB) 50 → 20; print lines to standard output off → on", entry.Detail);
    }

    [Theory]
    [InlineData("not-an-address", "isn't an email address")]
    [InlineData("a@b.example, two words@x.example", "isn't an email address")]
    public void Bad_addresses_are_refused(string addresses, string problem)
    {
        var config = Config();

        Assert.Contains(problem, config.Update(o => o.CheckpointEmail = addresses, Admin, null));
        Assert.Null(config.Current.CheckpointEmail);
        Assert.False(File.Exists(SettingsPath));
    }

    [Fact]
    public void Negative_numbers_and_other_outputs_are_refused()
    {
        var config = Config();

        Assert.Contains("can't be negative", config.Update(o => o.CheckpointMinutes = -1, Admin, null));
        Assert.Contains("only place", config.Update(o => o.Forward = "syslog", Admin, null));
    }

    [Fact]
    public void A_settings_file_edited_into_something_invalid_is_ignored()
    {
        File.WriteAllText(SettingsPath, """{ "Forward": "syslog", "CheckpointMinutes": "5" }""");

        var config = new AuditConfig(new AuditOptions(), [], SettingsPath, NullLogger.Instance);

        Assert.Equal((60, false), (config.Current.CheckpointMinutes, config.Current.ForwardsToStdout));
    }

    [Fact]
    public void The_log_follows_a_change_at_once()
    {
        var config = Config();
        var log = new ServerAudit(Path.Combine(_dir, "live.jsonl"), config: config);

        log.Record(AuditEvents.Auth, AuditEvents.SignIn, Admin);
        config.Update(o => o.RecordAddresses = false, Admin, null);
        log.Record(AuditEvents.Auth, AuditEvents.SignIn, Admin);

        Assert.Equal(["203.0.113.7", null], log.Read().Select(e => e.Address));
    }

    [Fact]
    public async Task Forwarding_starts_and_stops_with_the_setting_and_misses_nothing()
    {
        var config = Config();
        var log = new ServerAudit(Path.Combine(_dir, "fwd.jsonl"), config: config);
        var output = new StringWriter();
        var forwarder = new AuditForwarder(log, config, Path.Combine(_dir, "audit-forwarded"), output, NullLogger<AuditForwarder>.Instance);
        await forwarder.StartAsync(default);
        log.Record(AuditEvents.Auth, AuditEvents.SignIn, Admin, "before");
        Assert.False(forwarder.Running);

        config.Update(o => o.Forward = "stdout", Admin, log);
        log.Record(AuditEvents.Auth, AuditEvents.SignIn, Admin, "on");
        config.Update(o => o.Forward = null, Admin, log);
        log.Record(AuditEvents.Auth, AuditEvents.SignIn, Admin, "while off");
        var whileOff = output.ToString();
        config.Update(o => o.Forward = "stdout", Admin, log);
        await forwarder.StopAsync(default);

        Assert.DoesNotContain("\"before\"", output.ToString());
        Assert.DoesNotContain("while off", whileOff);
        var printed = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        // From the line after the one that first turned it on (written while it was still off), with none missed.
        Assert.Equal(log.Lines().Skip(2), printed);
    }
}
