using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using fuseraft.Web.Models;
using fuseraft.Web.Services.Email;
using fuseraft.Web.Services.Users;
using fuseraft.Web.Services.Webhooks;

namespace fuseraft.Web.Services.Audit;

/// <summary>One log's head when a checkpoint was taken: its last line's hash, which a later copy of the log must still hold.</summary>
public sealed record AuditHead(string Log, string Label, long Lines, string? Head, bool Intact, string? Problem);

/// <summary>Every log on this server at one moment, the server's first.</summary>
public sealed record AuditCheckpoint(DateTimeOffset At, IReadOnlyList<AuditHead> Logs)
{
    public bool Intact => Logs.All(l => l.Intact);

    /// <summary>Changes whenever a log does, so an unchanged checkpoint isn't sent again.</summary>
    public string Fingerprint => string.Join("\n", Logs.Select(l => $"{l.Log} {l.Lines} {l.Head} {l.Intact}"));
}

/// <summary>A checkpoint that went out, and to how many webhooks or addresses.</summary>
public sealed record AuditCheckpointSent(DateTimeOffset At, string Fingerprint, long Lines, string? Head, int To);

/// <summary>
/// Sends the audit logs' heads off this server, to admins' webhooks that take audit checkpoints and to the addresses in
/// <c>Fuseraft:Audit:CheckpointEmail</c>, when a log changed and at most as often as set, and once more as the server stops.
/// Anyone holding an old head can then show a log was cut short or rewritten, even by someone who controls this server.
/// </summary>
public sealed class AuditCheckpoints : IHostedService, IDisposable
{
    private const int MaxListed = 20;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly AuditSources _sources;
    private readonly WebhookNotifier _webhooks;
    private readonly IEmailSender _email;
    private readonly bool _emailEnabled;
    private readonly AuditConfig _config;
    private readonly string _statePath;
    private readonly string? _publicUrl;
    private readonly ILogger<AuditCheckpoints> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private State _state;
    private Task? _loop;

    internal Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;
    internal TimeSpan Tick { get; init; } = TimeSpan.FromMinutes(1);
    internal TimeSpan FinalWait { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>How many checkpoints were taken, for tests.</summary>
    internal int Taken { get; private set; }

    public AuditCheckpoints(AuditSources sources, WebhookNotifier webhooks, IEmailSender email, IOptions<EmailOptions> emailOptions,
        IOptions<WebOptions> web, AuditConfig config, ILogger<AuditCheckpoints> log)
    {
        _sources      = sources;
        _webhooks     = webhooks;
        _email        = email;
        _emailEnabled = emailOptions.Value.Enabled;
        _config       = config;
        _statePath    = Path.Combine(web.Value.ResolvedDataDirectory, "audit-checkpoints.json");
        _publicUrl    = string.IsNullOrWhiteSpace(web.Value.PublicUrl) ? null : web.Value.PublicUrl.TrimEnd('/');
        _log          = log;
        _state        = Load();
    }

    /// <summary>The last checkpoint sent to webhooks, or null.</summary>
    public AuditCheckpointSent? LastWebhook => _state.Webhooks;
    /// <summary>The last checkpoint emailed, or null.</summary>
    public AuditCheckpointSent? LastEmail => _state.Email;

    /// <summary>Whether an admin's webhook takes checkpoints now.</summary>
    // Read each time: an admin may change them on the Audit page.
    private AuditOptions Settings => _config.Current;

    public bool WebhooksOn => Settings.CheckpointMinutes > 0 && _webhooks.AnyWants(Notification(new(DateTimeOffset.UtcNow, [])));
    /// <summary>Whether checkpoints are emailed: addresses are set and the server can send email.</summary>
    public bool EmailOn => Settings.CheckpointEmails.Count > 0 && _emailEnabled;
    /// <summary>Addresses are set, but there's no SMTP server to send through.</summary>
    public bool EmailMisconfigured => Settings.CheckpointEmails.Count > 0 && !_emailEnabled;

    public int WebhookMinutes => Settings.CheckpointMinutes;
    public int EmailMinutes => Settings.CheckpointEmailMinutes;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (EmailMisconfigured)
            _log.LogWarning("Fuseraft:Audit:CheckpointEmail is set, but Fuseraft:Email has no SMTP server, so audit checkpoints can't be emailed.");
        _loop = LoopAsync();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping.Cancel();
        if (_loop is null) return;
        try { await FinishAsync(_loop).WaitAsync(FinalWait, cancellationToken); }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            _log.LogWarning(ex, "The last audit checkpoint wasn't sent before the server stopped");
        }

        async Task FinishAsync(Task loop)
        {
            await loop;
            await RunAsync(stopping: true);
        }
    }

    public void Dispose()
    {
        if (!_stopping.IsCancellationRequested) _stopping.Cancel();
    }

    private async Task LoopAsync()
    {
        using var timer = new PeriodicTimer(Tick);
        try
        {
            do
            {
                try { await RunAsync(stopping: false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "Couldn't take an audit checkpoint"); }
            }
            while (await timer.WaitForNextTickAsync(_stopping.Token));
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Sends the heads where they're due and have changed since they were last sent there; on stopping, wherever they changed.</summary>
    internal async Task RunAsync(bool stopping)
    {
        await _gate.WaitAsync();
        try
        {
            var now      = Now();
            var hooksDue = WebhooksOn && (stopping || Due(_state.Webhooks, Settings.CheckpointMinutes, now));
            var emailDue = EmailOn && (stopping || Due(_state.Email, Settings.CheckpointEmailMinutes, now));
            if (!hooksDue && !emailDue) return;

            var checkpoint = await TakeAsync(now);
            Taken++;
            if (hooksDue && checkpoint.Fingerprint != _state.Webhooks?.Fingerprint)
            {
                var n = Notification(checkpoint);
                if (_webhooks.AnyWants(n))
                {
                    var to = await _webhooks.SendAsync(n);
                    _state = _state with { Webhooks = Sent(checkpoint, to) };
                    Save();
                }
            }
            if (emailDue && checkpoint.Fingerprint != _state.Email?.Fingerprint)
            {
                var (subject, body) = Compose(checkpoint, _publicUrl);
                var to = 0;
                foreach (var address in Settings.CheckpointEmails)
                {
                    try
                    {
                        await _email.SendAsync(address, subject, body, _stopping.IsCancellationRequested ? default : _stopping.Token);
                        to++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _log.LogError(ex, "Couldn't email the audit checkpoint to {Address}", address);
                    }
                }
                if (to > 0)
                {
                    _state = _state with { Email = Sent(checkpoint, to) };
                    Save();
                }
            }
        }
        finally { _gate.Release(); }
    }

    private static bool Due(AuditCheckpointSent? last, int minutes, DateTimeOffset now) =>
        last is null || now - last.At >= TimeSpan.FromMinutes(minutes);

    private static AuditCheckpointSent Sent(AuditCheckpoint c, int to) =>
        new(c.At, c.Fingerprint, c.Logs[0].Lines, c.Logs[0].Head, to);

    /// <summary>Every log on this server's head now.</summary>
    internal async Task<AuditCheckpoint> TakeAsync(DateTimeOffset at)
    {
        var logs = new List<AuditHead>();
        foreach (var source in _sources.OnDisk())
        {
            var check = (await source.CheckAsync()).Check;
            logs.Add(new AuditHead(source.Id, source.Label, check.Seq ?? check.Lines, check.Head, check.Intact, check.Problem));
        }
        return new AuditCheckpoint(at, logs);
    }

    internal static AppNotification Notification(AuditCheckpoint c)
    {
        var server = c.Logs.FirstOrDefault();
        var broken = c.Logs.Count(l => !l.Intact);
        var title  = broken > 0
            ? $"Audit checkpoint: {broken} log{(broken == 1 ? " isn't" : "s aren't")} intact"
            : server is null ? "Audit checkpoint" : $"Audit checkpoint: the server's log at line {server.Lines}";
        var body = new StringBuilder();
        foreach (var l in c.Logs.OrderBy(l => l.Intact).Take(MaxListed))
            body.AppendLine(Line(l, 12));
        if (c.Logs.Count > MaxListed) body.AppendLine($"and {c.Logs.Count - MaxListed} more");
        return new AppNotification(NotificationKind.AuditHead, null, title, body.ToString().TrimEnd(), "/audit")
        {
            At    = c.At,
            Level = broken > 0 ? "err" : "info",
            Data  = new { logs = c.Logs.Select(l => new { log = l.Log, label = l.Label, lines = l.Lines, head = l.Head, intact = l.Intact, problem = l.Problem }) },
        };
    }

    private static string Line(AuditHead l, int? width) =>
        $"{l.Label}: " + (l.Lines == 0 ? "empty" : $"line {l.Lines}, head {(width is { } w && l.Head?.Length > w ? l.Head[..w] : l.Head)}")
        + (l.Intact ? "" : $" — NOT INTACT: {l.Problem}");

    internal static (string Subject, string Body) Compose(AuditCheckpoint c, string? publicUrl)
    {
        var where = publicUrl is null ? "" : $" for {publicUrl}";
        var subject = (c.Intact ? "fuseraft audit checkpoint" : "fuseraft audit checkpoint: a log isn't intact") + where;
        var body = new StringBuilder();
        body.AppendLine($"The audit logs' heads{where} at {c.At.UtcDateTime:yyyy-MM-dd HH:mm} UTC:");
        body.AppendLine();
        foreach (var l in c.Logs) body.AppendLine(Line(l, null));
        body.AppendLine();
        body.AppendLine("Keep this email. Each head is the hash of its log's last line when this was sent, and every later copy of");
        body.AppendLine("the log must still contain it. To check, export the logs from the Audit page (\"The logs as written\") and run:");
        body.AppendLine();
        body.AppendLine("    python3 verify.py --expect=HEAD server.jsonl");
        body.AppendLine();
        body.AppendLine("If the head isn't found, the log was cut short or rewritten since.");
        body.AppendLine("--");
        body.AppendLine("Sent because this address is in Fuseraft:Audit:CheckpointEmail.");
        return (subject, body.ToString());
    }

    private sealed record State(AuditCheckpointSent? Webhooks = null, AuditCheckpointSent? Email = null);

    private State Load()
    {
        try { return File.Exists(_statePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(_statePath), Json) ?? new() : new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Couldn't read {Path}; the next audit checkpoint goes out whether or not the logs changed", _statePath);
            return new();
        }
    }

    private void Save()
    {
        try
        {
            var tmp = _statePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_state, Json));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tmp, _statePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Couldn't save {Path}", _statePath);
        }
    }
}
