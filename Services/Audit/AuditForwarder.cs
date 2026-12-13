using System.Text.Json;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Audit;

/// <summary>
/// With <c>Fuseraft:Audit:Forward = stdout</c>, prints every line of the server's audit log to standard output exactly
/// as written, so the container's or journald's logs keep a copy that verifies like the file. Lines the <c>users</c> and
/// <c>invites</c> commands write from another process are picked up on the next write or within <see cref="Poll"/>,
/// and those written while the server was stopped, or forwarding was off, when it starts again: it goes on from the last
/// line it printed (kept in <c>audit-forwarded</c>). An admin can turn it on or off on the Audit page.
/// </summary>
public sealed class AuditForwarder(ServerAudit audit, AuditConfig config, string statePath, TextWriter output, ILogger<AuditForwarder> log)
    : IHostedService, IDisposable
{
    private readonly Lock _lock = new();
    private readonly Lock _switch = new();
    private long _last;
    private Timer? _timer;
    private bool _running;

    internal TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Whether lines are being printed now.</summary>
    public bool Running => _running;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        config.Changed += Apply;
        Apply();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        config.Changed -= Apply;
        lock (_switch) Off();
        return Task.CompletedTask;
    }

    private void Apply()
    {
        lock (_switch)
        {
            if (config.Current.ForwardsToStdout) On();
            else Off();
        }
    }

    private void On()
    {
        if (_running) return;
        lock (_lock)
        {
            if (LoadLast() is { } last) _last = last;
            else
            {
                _last = TailSeq();
                SaveLast();
            }
        }
        audit.Recorded += OnRecorded;
        _running = true;
        Pump();
        _timer = new Timer(_ => Pump(), null, Poll, Poll);
    }

    private void Off()
    {
        if (!_running) return;
        audit.Recorded -= OnRecorded;
        _timer?.Dispose();
        _timer = null;
        Pump();
        _running = false;
    }

    public void Dispose() => _timer?.Dispose();

    private void OnRecorded(ServerAuditEntry _) => Pump();

    /// <summary>Prints the lines written since the last one printed, oldest first.</summary>
    internal void Pump()
    {
        lock (_lock)
        {
            try
            {
                var fresh = new List<string>();
                long? newest = null;
                foreach (var line in audit.LinesBackwards())
                {
                    if (Seq(line) is not { } seq) continue;
                    newest ??= seq;
                    if (seq <= _last) break;
                    fresh.Add(line);
                }
                if (newest is { } n && n < _last)
                {
                    log.LogError("The audit log ends at line {Now}, but line {Last} was printed from it earlier: it was cut short or rewritten. " +
                                 "Printing from line {Now} on.", n, _last, n);
                    _last = n;
                    SaveLast();
                    return;
                }
                if (fresh.Count == 0) return;
                fresh.Reverse();
                foreach (var line in fresh) output.Write(line + "\n");
                output.Flush();
                _last = Seq(fresh[^1])!.Value;
                SaveLast();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                log.LogError(ex, "Couldn't forward the audit log to standard output");
            }
        }
    }

    private long TailSeq() => audit.LinesBackwards().Select(Seq).FirstOrDefault(s => s is not null) ?? 0;

    private static long? Seq(string line) => AuditFiles.SeqOf(line);

    private long? LoadLast()
    {
        try { return File.Exists(statePath) && long.TryParse(File.ReadAllText(statePath).Trim(), out var n) ? n : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private void SaveLast()
    {
        try
        {
            var tmp = statePath + ".tmp";
            File.WriteAllText(tmp, _last.ToString(System.Globalization.CultureInfo.InvariantCulture));
            File.Move(tmp, statePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.LogWarning(ex, "Couldn't save {Path}", statePath);
        }
    }
}
