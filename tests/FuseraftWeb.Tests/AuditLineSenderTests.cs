using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Daemons;
using fuseraft.Web.Services.Users;
using fuseraft.Web.Services.Webhooks;

namespace FuseraftWeb.Tests;

public sealed class AuditLineSenderTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

    private readonly HitlBroker _broker   = new();
    private readonly Accounts   _accounts = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("fw-audit-lines").FullName;
    private readonly WebhookStore _store;
    private readonly NotificationService _notifications;
    private readonly WebhookNotifier _notifier;
    private readonly WebUser _bob;
    private DateTimeOffset _now = T0;

    public AuditLineSenderTests()
    {
        var cli      = new FakeCli();
        var profiles = new ModelProfileRegistry { UseKeychain = false };
        _notifications = new NotificationService(_broker,
            new SessionHostService(cli, _broker, _accounts.Store, profiles, NullLogger<SessionHostService>.Instance),
            new ReplService(profiles, cli, _broker),
            new DaemonService([], _broker, () => throw new InvalidOperationException("no daemons here")),
            new ScheduleTicker(cli, _accounts.Store, profiles, Options.Create(new WebOptions()), NullLogger<ScheduleTicker>.Instance));
        _store    = new WebhookStore(Path.Combine(_dir, "webhooks.json"), new EphemeralDataProtectionProvider());
        var options = new WebhookOptions();
        _notifier = new WebhookNotifier(_notifications, _accounts.Store, _store, new WebhookClient(new FakeHandler(HttpStatusCode.OK), options),
            Options.Create(options), Options.Create(new WebOptions()), NullLogger<WebhookNotifier>.Instance);
        _bob = _accounts.Add("bob");
    }

    public void Dispose()
    {
        _notifier.Dispose();
        _notifications.Dispose();
        _accounts.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private AuditLineSender Sender(FakeHandler handler) =>
        new(_accounts.Audit, _store, _accounts.Store, new WebhookClient(handler, new WebhookOptions()), _notifier,
            Options.Create(new WebhookOptions()), Options.Create(new WebOptions { DataDirectory = _dir }), NullLogger<AuditLineSender>.Instance)
        {
            Now = () => _now,
        };

    private Webhook Hook(WebUser owner, bool lines = true, WebhookFormat format = WebhookFormat.JsonLines) =>
        _store.Add(new Webhook { OwnerId = owner.Id, Name = owner.UserName, Url = $"https://splunk.example.com/{owner.UserName}",
            Format = format, AuditLines = lines, Attention = false, Results = false }, AuditActor.System);

    private void Record(string who) => _accounts.Audit.Record(AuditEvents.Auth, AuditEvents.SignIn, new AuditActor(null, who, "password"));

    private static List<string> Received(FakeHandler handler, string path = "/alice")
    {
        lock (handler.Requests)
            return [.. handler.Requests.Where(r => r.Request.RequestUri!.AbsolutePath == path)
                .SelectMany(r => r.Body.Split('\n', StringSplitOptions.RemoveEmptyEntries))];
    }

    [Fact]
    public async Task EveryLine_GoesOnce_InOrder_AsWritten()
    {
        var handler = new FakeHandler(HttpStatusCode.OK);
        var hook = Hook(_accounts.Alice);
        var sender = Sender(handler);

        await sender.SendAllAsync();
        Record("carol");
        await sender.SendAllAsync();
        await sender.SendAllAsync();

        Assert.Equal(_accounts.Audit.Lines(), Received(handler));
        Assert.Equal(_accounts.Audit.LastSeq(), sender.SentThrough(hook.Id));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task ALongLog_GoesInBatches()
    {
        for (var i = 0; i < AuditLineSender.Batch + 10; i++) Record("x");
        var handler = new FakeHandler(HttpStatusCode.OK);
        Hook(_accounts.Alice);

        await Sender(handler).SendAllAsync();

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(_accounts.Audit.Lines(), Received(handler));
    }

    [Fact]
    public async Task AReceiverThatsDown_GetsWhatItMissed_AfterAWait()
    {
        var handler = new FakeHandler(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        var hook = Hook(_accounts.Alice);
        var sender = Sender(handler);

        await sender.SendAllAsync();
        Assert.Null(sender.SentThrough(hook.Id));
        Record("while down");
        await sender.SendAllAsync();
        Assert.Single(handler.Requests);

        _now = T0.AddSeconds(6);
        await sender.SendAllAsync();

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(_accounts.Audit.Lines(), handler.Requests[^1].Body.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(_accounts.Audit.LastSeq(), sender.SentThrough(hook.Id));
        Assert.False(_notifier.Deliveries(hook.Id)[^1].Succeeded);
        Assert.True(_notifier.Deliveries(hook.Id)[0].Succeeded);
    }

    [Fact]
    public async Task ARestart_PicksUpWhereItLeftOff()
    {
        var handler = new FakeHandler(HttpStatusCode.OK);
        Hook(_accounts.Alice);
        await Sender(handler).SendAllAsync();
        var before = handler.Requests.Count;

        Record("after restart");
        await Sender(handler).SendAllAsync();

        Assert.Equal(before + 1, handler.Requests.Count);
        Assert.Contains("after restart", Assert.Single(handler.Requests[^1].Body.Split('\n', StringSplitOptions.RemoveEmptyEntries)));
    }

    [Fact]
    public async Task OnlyAdminsWebhooksWithTheOptionOn_AndNotSlack_TakeTheLines()
    {
        var handler = new FakeHandler(HttpStatusCode.OK);
        Hook(_bob);
        Hook(_accounts.Alice, lines: false);
        _store.Add(new Webhook { OwnerId = _accounts.Alice.Id, Name = "slack", Url = "https://splunk.example.com/slack",
            Format = WebhookFormat.Slack, AuditLines = true }, AuditActor.System);

        await Sender(handler).SendAllAsync();

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ARotatedAndPrunedLog_IsSentFromTheOldestLineKept()
    {
        var audit = new ServerAudit(Path.Combine(_dir, "rot", "audit.jsonl"), rotateBytes: 1);
        for (var i = 0; i < 4; i++) audit.Record(AuditEvents.Auth, AuditEvents.SignIn, AuditActor.System);
        Assert.Null(audit.Prune(audit.Segments()[0].Name, AuditActor.System));
        var handler = new FakeHandler(HttpStatusCode.OK);
        Hook(_accounts.Alice);
        var sender = new AuditLineSender(audit, _store, _accounts.Store, new WebhookClient(handler, new WebhookOptions()), _notifier,
            Options.Create(new WebhookOptions()), Options.Create(new WebOptions { DataDirectory = _dir }), NullLogger<AuditLineSender>.Instance);

        await sender.SendAllAsync();

        Assert.Equal(audit.Lines(), Received(handler));
        Assert.Equal([2L, 3, 4, 5], Received(handler).Select(l => AuditFiles.SeqOf(l)!.Value));
    }
}
