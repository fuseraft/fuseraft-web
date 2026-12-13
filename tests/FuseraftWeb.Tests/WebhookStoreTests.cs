using fuseraft.Web.Services.Audit;
using Microsoft.AspNetCore.DataProtection;
using fuseraft.Web.Services.Webhooks;

namespace FuseraftWeb.Tests;

public sealed class WebhookStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fuseraft-web-webhooks").FullName;
    private readonly EphemeralDataProtectionProvider _protection = new();
    private string FilePath => Path.Combine(_dir, "webhooks.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Secret_IsEncryptedOnDisk_AndSurvivesAReload()
    {
        var hook = new WebhookStore(FilePath, _protection).Add(new Webhook { OwnerId = "bob", Name = "ci", Url = "https://h.example.com" }, AuditActor.System);

        var reloaded = new WebhookStore(FilePath, _protection);
        var secret = reloaded.Secret(hook.Id)!;

        Assert.StartsWith("whsec_", secret);
        Assert.Equal(32, Convert.FromBase64String(secret[6..]).Length);
        Assert.DoesNotContain(secret, File.ReadAllText(FilePath));
        Assert.DoesNotContain("h.example.com", File.ReadAllText(FilePath));
        Assert.Equal(("ci", "https://h.example.com"), (Assert.Single(reloaded.For("bob")).Name, reloaded.Find(hook.Id)!.Url));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(FilePath));
    }

    [Fact]
    public void RegenerateSecret_ReplacesIt()
    {
        var store = new WebhookStore(FilePath, _protection);
        var hook = store.Add(new Webhook { OwnerId = "bob", Url = "https://h.example.com" }, AuditActor.System);
        var before = store.Secret(hook.Id);

        var after = store.RegenerateSecret(hook.Id, AuditActor.System);

        Assert.NotEqual(before, after);
        Assert.Equal(after, store.Secret(hook.Id));
    }

    [Fact]
    public void Hooks_HandedOut_AreCopies()
    {
        var store = new WebhookStore(FilePath, _protection);
        var hook = store.Add(new Webhook { OwnerId = "bob", Url = "https://h.example.com" }, AuditActor.System);

        store.Find(hook.Id)!.Url = "https://elsewhere.example.com";

        Assert.Equal("https://h.example.com", store.Find(hook.Id)!.Url);
    }

    [Fact]
    public void EachUser_HasALimit()
    {
        var store = new WebhookStore(FilePath, _protection);
        for (var i = 0; i < WebhookStore.MaxPerUser; i++) store.Add(new Webhook { OwnerId = "bob", Url = "https://h.example.com" }, AuditActor.System);

        Assert.Throws<InvalidOperationException>(() => store.Add(new Webhook { OwnerId = "bob", Url = "https://h.example.com" }, AuditActor.System));
        store.Add(new Webhook { OwnerId = "carol", Url = "https://h.example.com" }, AuditActor.System);
    }

    [Fact]
    public void AfterTheKeysChange_AWebhookIsOff_AndHasNoSecret()
    {
        var hook = new WebhookStore(FilePath, _protection).Add(new Webhook { OwnerId = "bob", Url = "https://h.example.com" }, AuditActor.System);

        var rekeyed = new WebhookStore(FilePath, new EphemeralDataProtectionProvider());

        Assert.Null(rekeyed.Secret(hook.Id));
        Assert.False(rekeyed.Find(hook.Id)!.Enabled);
    }

    [Fact]
    public void Changes_are_recorded_with_the_host_only_and_never_the_secret()
    {
        var audit = new ServerAudit(Path.Combine(_dir, "audit.jsonl"));
        var store = new WebhookStore(FilePath, _protection, audit: audit);
        var by    = new AuditActor("b1", "bob", "web");

        var hook = store.Add(new Webhook { OwnerId = "b1", Name = "ci", Url = "https://hooks.slack.com/services/MARKER/path", Format = WebhookFormat.Slack }, by);
        store.Update(hook.Id, h => { h.Enabled = false; h.Replies = true; }, by);
        store.Update(hook.Id, h => h.Name = "ci", by);
        var secret = store.RegenerateSecret(hook.Id, by);
        store.Delete(hook.Id, by);

        Assert.Equal(["webhookAdded", "webhookChanged", "webhookChanged", "webhookRemoved"], audit.Read().Select(e => e.Event));
        Assert.Equal("Slack to hooks.slack.com", audit.Read()[0].Detail);
        Assert.Equal("turned off, replies on", audit.Read()[1].Detail);
        var log = File.ReadAllText(audit.Path);
        Assert.DoesNotContain("MARKER", log);
        Assert.DoesNotContain(secret, log);
    }

    [Fact]
    public void Headers_AreEncrypted_OnlyTheirNamesAreRecorded_AndTheySurviveAReload()
    {
        var audit = new ServerAudit(Path.Combine(_dir, "audit.jsonl"));
        var store = new WebhookStore(FilePath, _protection, audit: audit);
        var hook  = store.Add(new Webhook { OwnerId = "b1", Name = "splunk", Url = "https://splunk.example.com/raw" }, AuditActor.System);

        Assert.Null(store.SetHeader(hook.Id, "Authorization", "Splunk MARKER-ONE", AuditActor.System));
        Assert.Null(store.SetHeader(hook.Id, "authorization", "Splunk MARKER-TWO", AuditActor.System));
        Assert.Contains("set by the server", store.SetHeader(hook.Id, "Host", "x", AuditActor.System));

        var reloaded = new WebhookStore(FilePath, _protection);
        Assert.Equal([KeyValuePair.Create("authorization", "Splunk MARKER-TWO")], reloaded.Headers(hook.Id));
        Assert.Equal(["authorization"], reloaded.Find(hook.Id)!.HeaderNames);
        Assert.DoesNotContain("MARKER", File.ReadAllText(FilePath));
        Assert.DoesNotContain("MARKER", File.ReadAllText(audit.Path));
        Assert.Equal(["header Authorization added", "header authorization replaced"],
            audit.Read().Where(e => e.Event == "webhookChanged").Select(e => e.Detail));

        store.RemoveHeader(hook.Id, "AUTHORIZATION", AuditActor.System);
        Assert.Empty(store.Headers(hook.Id)!);
        Assert.Empty(store.Find(hook.Id)!.HeaderNames);
    }

    [Fact]
    public void Headers_AreLimited()
    {
        var store = new WebhookStore(FilePath, _protection);
        var hook  = store.Add(new Webhook { OwnerId = "b1", Name = "x", Url = "https://h.example.com" }, AuditActor.System);
        for (var i = 0; i < WebhookHeaders.Max; i++) Assert.Null(store.SetHeader(hook.Id, $"X-{i}", "v", AuditActor.System));

        Assert.Contains("at most", store.SetHeader(hook.Id, "X-more", "v", AuditActor.System));
        Assert.Null(store.SetHeader(hook.Id, "X-0", "replaced", AuditActor.System));
    }

    [Fact]
    public void AfterTheKeysChange_HeadersCantBeRead()
    {
        var hook = new WebhookStore(FilePath, _protection).Add(new Webhook { OwnerId = "b", Name = "x", Url = "https://h.example.com" }, AuditActor.System);
        new WebhookStore(FilePath, _protection).SetHeader(hook.Id, "Authorization", "t", AuditActor.System);

        Assert.Null(new WebhookStore(FilePath, new EphemeralDataProtectionProvider()).Headers(hook.Id));
    }
}
