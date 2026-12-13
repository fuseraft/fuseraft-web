using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Crews;
using fuseraft.Web.Services.Daemons;
using fuseraft.Web.Services.Email;
using fuseraft.Web.Services.Users;
using fuseraft.Web.Services.Webhooks;

namespace FuseraftWeb.Tests;

public sealed class AuditCheckpointsTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

    private readonly HitlBroker _broker   = new();
    private readonly Accounts   _accounts = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("fw-audit-checkpoints").FullName;
    private readonly WebhookStore _store;
    private readonly FakeHandler _handler = new(HttpStatusCode.OK);
    private readonly NotificationService _notifications;
    private readonly DaemonService _daemons;
    private readonly DaemonBots _daemonBots;
    private readonly AuditSources _sources;
    private readonly WebhookNotifier _notifier;
    private readonly Sender _email = new();
    private readonly WebUser _bob;

    public AuditCheckpointsTests()
    {
        var cli      = new FakeCli();
        var profiles = new ModelProfileRegistry { UseKeychain = false };
        _daemons     = new DaemonService([], _broker, () => throw new InvalidOperationException("no daemons here"));
        _notifications = new NotificationService(_broker,
            new SessionHostService(cli, _broker, _accounts.Store, profiles, NullLogger<SessionHostService>.Instance),
            new ReplService(profiles, cli, _broker), _daemons,
            new ScheduleTicker(cli, _accounts.Store, profiles, Options.Create(new WebOptions()), NullLogger<ScheduleTicker>.Instance));
        _store      = new WebhookStore(Path.Combine(_dir, "webhooks.json"), new EphemeralDataProtectionProvider());
        _daemonBots = new DaemonBots(_daemons, NullLogger<DaemonBots>.Instance);
        _sources    = new AuditSources(_accounts.Audit, _accounts.Store, new CrewStore(Path.Combine(_dir, "data"), _accounts.Audit),
            _daemonBots, new AuditWitness(Path.Combine(_dir, "heads.json")));
        var options = new WebhookOptions();
        _notifier = new WebhookNotifier(_notifications, _accounts.Store, _store, new WebhookClient(_handler, options),
            Options.Create(options), Options.Create(new WebOptions()), NullLogger<WebhookNotifier>.Instance)
        {
            RetryDelays = [TimeSpan.FromMilliseconds(10)],
        };
        _bob = _accounts.Add("bob");
    }

    public void Dispose()
    {
        _notifier.Dispose();
        _daemonBots.Dispose();
        _notifications.Dispose();
        _accounts.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private AuditCheckpoints Checkpoints(DateTimeOffset? now = null, AuditOptions? audit = null, bool smtp = false, AuditConfig? config = null) => new(
        _sources, _notifier, _email,
        Options.Create(smtp ? new EmailOptions { Host = "smtp.example.com", From = "fuseraft@example.com" } : new EmailOptions()),
        Options.Create(new WebOptions { DataDirectory = _dir, PublicUrl = "https://fuseraft.example.com" }),
        config ?? AuditConfig.Fixed(audit ?? new AuditOptions()), NullLogger<AuditCheckpoints>.Instance)
    {
        Now = () => now ?? T0,
    };

    private Webhook Hook(WebUser owner, bool audit = true) =>
        _store.Add(new Webhook { OwnerId = owner.Id, Name = owner.UserName, Url = $"https://hooks.example.com/{owner.UserName}", Audit = audit },
            AuditActor.System);

    private List<(string Path, JsonElement Body)> Posts()
    {
        lock (_handler.Requests)
            return [.. _handler.Requests.Select(r => (r.Request.RequestUri!.AbsolutePath, JsonDocument.Parse(r.Body).RootElement.Clone()))];
    }

    private string ServerHead => _accounts.Audit.Verify().Head!;

    [Fact]
    public async Task Heads_GoOnlyToAdminsWebhooksThatTakeCheckpoints()
    {
        Hook(_accounts.Alice);
        Hook(_bob);
        _store.Add(new Webhook { OwnerId = _accounts.Alice.Id, Name = "plain", Url = "https://hooks.example.com/plain" }, AuditActor.System);
        BotLogs.Put(_bob.Home, Path.Combine(_dir, "site"), "ops");
        var checkpoints = Checkpoints();

        await checkpoints.RunAsync(stopping: false);

        var (path, body) = Assert.Single(Posts());
        Assert.Equal("/alice", path);
        Assert.Equal("audit.head", body.GetProperty("type").GetString());
        var logs = body.GetProperty("data").GetProperty("logs").EnumerateArray().ToList();
        Assert.Equal((AuditRow.ServerId, ServerHead), (logs[0].GetProperty("log").GetString(), logs[0].GetProperty("head").GetString()));
        Assert.Contains(logs, l => l.GetProperty("head").GetString() == BotLogs.CliHead && l.GetProperty("lines").GetInt64() == 3);
        Assert.Equal(1, checkpoints.LastWebhook!.To);
        Assert.Equal(ServerHead, checkpoints.LastWebhook.Head);
    }

    [Fact]
    public async Task Heads_AreSentWhenChangedAndDue_AndNotRepeated()
    {
        Hook(_accounts.Alice);
        await Checkpoints(T0).RunAsync(stopping: false);

        await Checkpoints(T0.AddMinutes(61)).RunAsync(stopping: false);
        Assert.Single(Posts());

        _accounts.Audit.Record(AuditEvents.Auth, AuditEvents.SignIn, AuditActor.System);
        await Checkpoints(T0.AddMinutes(30)).RunAsync(stopping: false);
        Assert.Single(Posts());

        await Checkpoints(T0.AddMinutes(61)).RunAsync(stopping: false);
        Assert.Equal(2, Posts().Count);
        Assert.Equal(ServerHead, Posts()[1].Body.GetProperty("data").GetProperty("logs")[0].GetProperty("head").GetString());
    }

    [Fact]
    public async Task Stopping_SendsChangedHeadsBeforeTheyreDue()
    {
        Hook(_accounts.Alice);
        await Checkpoints(T0).RunAsync(stopping: false);
        _accounts.Audit.Record(AuditEvents.Auth, AuditEvents.SignIn, AuditActor.System);

        await Checkpoints(T0.AddMinutes(1)).RunAsync(stopping: true);

        Assert.Equal(2, Posts().Count);
    }

    [Fact]
    public async Task WithNowhereToSendThem_NoCheckpointIsTaken()
    {
        _store.Add(new Webhook { OwnerId = _accounts.Alice.Id, Name = "plain", Url = "https://hooks.example.com/plain" }, AuditActor.System);
        var checkpoints = Checkpoints();

        await checkpoints.RunAsync(stopping: false);
        await checkpoints.RunAsync(stopping: true);

        Assert.Equal(0, checkpoints.Taken);
    }

    [Fact]
    public async Task Checkpoints_CanBeTurnedOff()
    {
        Hook(_accounts.Alice);
        var checkpoints = Checkpoints(audit: new AuditOptions { CheckpointMinutes = 0 });

        await checkpoints.RunAsync(stopping: true);

        Assert.Empty(Posts());
        Assert.False(checkpoints.WebhooksOn);
    }

    [Fact]
    public async Task ABrokenLog_IsSentAsAnError()
    {
        Hook(_accounts.Alice);
        var lines = File.ReadAllLines(_accounts.Audit.Path);
        lines[0] = lines[0].Replace("alice", "mallory");
        File.WriteAllLines(_accounts.Audit.Path, lines);

        await Checkpoints().RunAsync(stopping: false);

        var body = Assert.Single(Posts()).Body;
        Assert.Equal("err", body.GetProperty("level").GetString());
        Assert.Contains("isn't intact", body.GetProperty("title").GetString());
        Assert.False(body.GetProperty("data").GetProperty("logs")[0].GetProperty("intact").GetBoolean());
    }

    [Fact]
    public async Task Email_GoesToEachAddress_WithTheFullHeads()
    {
        var checkpoints = Checkpoints(audit: new AuditOptions { CheckpointEmail = "auditor@example.com; backup@example.org" }, smtp: true);

        await checkpoints.RunAsync(stopping: false);

        Assert.Equal(["auditor@example.com", "backup@example.org"], _email.Sent.Select(s => s.To));
        Assert.Contains(ServerHead, _email.Sent[0].Body);
        Assert.Contains("--expect=", _email.Sent[0].Body);
        Assert.Contains("https://fuseraft.example.com", _email.Sent[0].Subject);
        Assert.Equal(2, checkpoints.LastEmail!.To);
        Assert.Empty(Posts());
    }

    [Fact]
    public async Task Email_WaitsItsOwnInterval()
    {
        var audit = new AuditOptions { CheckpointEmail = "auditor@example.com" };
        await Checkpoints(T0, audit, smtp: true).RunAsync(stopping: false);
        _accounts.Audit.Record(AuditEvents.Auth, AuditEvents.SignIn, AuditActor.System);

        await Checkpoints(T0.AddHours(2), audit, smtp: true).RunAsync(stopping: false);
        Assert.Single(_email.Sent);

        await Checkpoints(T0.AddDays(1), audit, smtp: true).RunAsync(stopping: false);
        Assert.Equal(2, _email.Sent.Count);
    }

    [Fact]
    public async Task Email_WithoutAnSmtpServer_IsntSentAndSaysSo()
    {
        var checkpoints = Checkpoints(audit: new AuditOptions { CheckpointEmail = "auditor@example.com" });

        await checkpoints.RunAsync(stopping: true);

        Assert.Empty(_email.Sent);
        Assert.True(checkpoints.EmailMisconfigured);
        Assert.False(checkpoints.EmailOn);
    }

    [Fact]
    public async Task WhatWasSent_IsRememberedAcrossRestarts()
    {
        Hook(_accounts.Alice);
        await Checkpoints(T0).RunAsync(stopping: true);

        var restarted = Checkpoints(T0.AddDays(1));
        Assert.Equal(T0, restarted.LastWebhook!.At);
        await restarted.RunAsync(stopping: false);

        Assert.Single(Posts());
    }

    [Theory]
    [InlineData("stdout", null)]
    [InlineData(" STDOUT ", null)]
    [InlineData("", null)]
    [InlineData("syslog", "only place")]
    public void Forward_AcceptsOnlyStdout(string forward, string? problem)
    {
        var found = new AuditOptions { Forward = forward }.Problem();
        if (problem is null) Assert.Null(found);
        else Assert.Contains(problem, found);
    }

    private sealed class Sender : IEmailSender
    {
        public List<(string To, string Subject, string Body)> Sent { get; } = [];

        public Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken = default)
        {
            lock (Sent) Sent.Add((to, subject, body));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void Checkpoint_emails_follow_an_admins_change_without_a_restart()
    {
        var config = new AuditConfig(new AuditOptions(), [], null);
        var checkpoints = Checkpoints(smtp: true, config: config);
        Assert.False(checkpoints.EmailOn);

        config.Update(o => { o.CheckpointEmail = "auditor@example.com"; o.CheckpointEmailMinutes = 30; },
            new AuditActor("a1", "alice", "web", null), null);

        Assert.True(checkpoints.EmailOn);
        Assert.Equal(30, checkpoints.EmailMinutes);
    }
}
