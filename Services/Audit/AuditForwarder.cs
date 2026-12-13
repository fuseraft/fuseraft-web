using System.Text.Json;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Audit;

/// <summary>
/// With <c>Fuseraft:Audit:Forward = stdout</c>, prints every line of the server's audit log to standard output exactly
/// as written, so the container's or journald's logs keep a copy that verifies like the file. Lines the <c>users</c> and
/// <c>invites</c> commands write from another process are picked up on the next write or within <see cref="Poll"/>,
/// and those written while the server was stopped when it starts, from the last line it printed (kept in <c>audit-forwarded</c>).
/// </summary>
public sealed class AuditForwarder(ServerAudit audit, AuditOptions options, string statePath, TextWriter output, ILogger<AuditForwarder> log)
    : IHostedService, IDisposable
{
    private readonly Lock _lock = new();
    private long _last;
    private Timer? _timer;

    internal TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(30);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.ForwardsToStdout) return Task.CompletedTask;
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
        Pump();
        _timer = new Timer(_ => Pump(), null, Poll, Poll);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (!options.ForwardsToStdout) return Task.CompletedTask;
        audit.Recorded -= OnRecorded;
        _timer?.Dispose();
        _timer = null;
        Pump();
        return Task.CompletedTask;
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
