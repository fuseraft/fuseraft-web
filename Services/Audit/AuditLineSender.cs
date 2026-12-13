using System.Text.Json;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Users;
using fuseraft.Web.Services.Webhooks;

namespace fuseraft.Web.Services.Audit;

/// <summary>
/// Sends every line of the server's audit log, as written and in order, to admins' webhooks with <see cref="Webhook.AuditLines"/>
/// on: to Splunk's HTTP Event Collector or any log collector that takes HTTP. Each webhook starts from the oldest line kept
/// and remembers the last one it took (<c>audit-webhook-lines.json</c>), so it catches up after an outage or a restart,
/// and takes lines the <c>users</c> and <c>invites</c> commands wrote within <see cref="Poll"/>.
/// </summary>
public sealed class AuditLineSender : IHostedService, IDisposable
{
    public const int Batch = 500;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly ServerAudit _audit;
    private readonly WebhookStore _store;
    private readonly UserStore _users;
    private readonly WebhookClient _client;
    private readonly WebhookNotifier _notifier;
    private readonly WebhookOptions _options;
    private readonly string _statePath;
    private readonly ILogger<AuditLineSender> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly CancellationTokenSource _stopping = new();
    private readonly Dictionary<string, (int Failures, DateTimeOffset Next)> _backoff = [];
    private readonly Dictionary<string, long> _sent;
    private Task? _loop;

    internal Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;
    internal TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(30);
    internal TimeSpan[] RetryDelays { get; init; } =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5)];

    public AuditLineSender(ServerAudit audit, WebhookStore store, UserStore users, WebhookClient client, WebhookNotifier notifier,
        IOptions<WebhookOptions> options, IOptions<WebOptions> web, ILogger<AuditLineSender> log)
    {
        _audit     = audit;
        _store     = store;
        _users     = users;
        _client    = client;
        _notifier  = notifier;
        _options   = options.Value;
        _statePath = Path.Combine(web.Value.ResolvedDataDirectory, "audit-webhook-lines.json");
        _log       = log;
        _sent      = Load();
    }

    /// <summary>The last line the webhook took, or null before its first.</summary>
    public long? SentThrough(string hookId)
    {
        lock (_sent) return _sent.TryGetValue(hookId, out var seq) ? seq : null;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.Enabled) return Task.CompletedTask;
        _audit.Recorded += OnRecorded;
        _loop = LoopAsync();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _audit.Recorded -= OnRecorded;
        _stopping.Cancel();
        if (_loop is not null)
            try { await _loop.WaitAsync(cancellationToken); }
            catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        if (!_stopping.IsCancellationRequested) _stopping.Cancel();
    }

    private void OnRecorded(ServerAuditEntry _) => Wake();

    /// <summary>Sends what's new now rather than at the next poll, as after a webhook's lines were turned on.</summary>
    public void Wake()
    {
        try { if (_wake.CurrentCount == 0) _wake.Release(); }
        catch (SemaphoreFullException) { }
    }

    private async Task LoopAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            try { await SendAllAsync(); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { _log.LogError(ex, "Couldn't send the audit log to webhooks"); }
            try { await _wake.WaitAsync(Poll, _stopping.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Sends each webhook that takes the lines everything it hasn't had yet, unless it's waiting to retry.</summary>
    internal async Task SendAllAsync()
    {
        await _gate.WaitAsync(_stopping.Token);
        try
        {
            foreach (var hook in _store.All().Where(Takes))
                await SendAsync(hook);
        }
        finally { _gate.Release(); }
    }

    internal bool Takes(Webhook hook) =>
        _options.Enabled && hook.Enabled && hook.AuditLines && hook.Format != WebhookFormat.Slack
        && _users.Find(hook.OwnerId) is { IsAdmin: true, Disabled: false } owner && _options.MayAdd(owner);

    private async Task SendAsync(Webhook hook)
    {
        if (_backoff.TryGetValue(hook.Id, out var wait) && wait.Next > Now()) return;
        var cursor = SentThrough(hook.Id) ?? 0;
        if (_audit.LastSeq() is var last && last < cursor)
        {
            _log.LogError("The audit log ends at line {Last}, but webhook {Name} already took line {Cursor}: the log was cut short or " +
                          "rewritten. Sending from line {Last} on.", last, hook.Name, cursor, last);
            Remember(hook.Id, last);
            return;
        }
        while (!_stopping.IsCancellationRequested)
        {
            var lines = _audit.After(cursor, Batch);
            if (lines.Count == 0) return;
            if (_store.Secret(hook.Id) is not { } secret || _store.Headers(hook.Id) is not { } headers)
            {
                Failed(hook, new WebhookDelivery(DateTimeOffset.UtcNow, "audit log lines", null,
                    "It can't be read since the server's keys changed. Delete it and add it again."));
                return;
            }
            var (delivery, _) = await _client.SendLinesAsync(hook, secret, headers, lines[0].Seq, lines[^1].Seq,
                [.. lines.Select(l => l.Line)], _stopping.Token);
            if (!delivery.Succeeded)
            {
                Failed(hook, delivery);
                return;
            }
            _notifier.Record(hook.Id, delivery);
            _backoff.Remove(hook.Id);
            cursor = lines[^1].Seq;
            Remember(hook.Id, cursor);
        }
    }

    private void Failed(Webhook hook, WebhookDelivery delivery)
    {
        _notifier.Record(hook.Id, delivery);
        var failures = _backoff.TryGetValue(hook.Id, out var b) ? b.Failures + 1 : 1;
        var delay = RetryDelays[Math.Min(failures, RetryDelays.Length) - 1];
        _backoff[hook.Id] = (failures, Now() + delay);
        if (failures == 1 || failures % 10 == 0)
            _log.LogWarning("Webhook {Name} didn't take the audit log's lines ({Error}); trying again in {Delay}", hook.Name, delivery.Error, delay);
    }

    private void Remember(string hookId, long seq)
    {
        lock (_sent)
        {
            _sent[hookId] = seq;
            try
            {
                var tmp = _statePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_sent, Json));
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.Move(tmp, _statePath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "Couldn't save {Path}", _statePath);
            }
        }
    }

    private Dictionary<string, long> Load()
    {
        try { return File.Exists(_statePath) ? JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(_statePath)) ?? [] : []; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Couldn't read {Path}; webhooks taking the audit log start again from its oldest line", _statePath);
            return [];
        }
    }
}
