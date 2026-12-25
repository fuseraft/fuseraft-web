using System.Collections.Concurrent;
using System.Text.Json;
using fuseraft.Web.Models;
using fuseraft.Web.Services.Crews;
using fuseraft.Web.Services.Daemons;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Audit;

/// <summary>A log's check, with the key its head is kept under so a person can trust a log that was replaced.</summary>
public sealed record AuditSourceCheck(string SourceId, string Source, WireBotAuditCheck Check, string? WitnessKey);

/// <summary>One audit log the Audit page reads: the server's, or one bot's.</summary>
public interface IAuditSource
{
    /// <summary>Stable across visits, so it can be in a link.</summary>
    string Id    { get; }
    string Label { get; }
    /// <summary>The whole log as written, oldest first, for an export that checks; null for a log on another machine or a part of one.</summary>
    IEnumerable<string>? Written();

    /// <summary>The files the whole log is in, oldest first, to copy byte for byte; null for a log on another machine or a part of one.</summary>
    IReadOnlyList<string>? Files { get; }

    /// <summary>The newest <paramref name="count"/> rows <paramref name="where"/> accepts, newest first, before sequence <paramref name="before"/>.</summary>
    Task<IReadOnlyList<AuditRow>> PageAsync(int count, Func<AuditRow, bool> where, long? before, CancellationToken ct = default);

    Task<AuditSourceCheck> CheckAsync(CancellationToken ct = default);
}

/// <summary>The server's own log, or the part of it <paramref name="only"/> accepts (a crew's changes).</summary>
public sealed class ServerAuditSource(ServerAudit audit, Func<ServerAuditEntry, bool>? only = null, string? label = null) : IAuditSource
{
    public string  Id    => AuditRow.ServerId;
    public string  Label => label ?? AuditRow.ServerLabel;
    public IEnumerable<string>? Written() => only is null ? audit.Lines() : null;

    public IReadOnlyList<string>? Files => only is null ? audit.Files() : null;

    /// <summary>Whether a line just written belongs here, for a page that shows lines as they come.</summary>
    public bool Accepts(ServerAuditEntry e) => only?.Invoke(e) ?? true;

    public Task<IReadOnlyList<AuditRow>> PageAsync(int count, Func<AuditRow, bool> where, long? before, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AuditRow>>([.. audit
            .Recent(count, e => (only?.Invoke(e) ?? true) && where(AuditRow.Of(e, Id, Label)), before)
            .Select(e => AuditRow.Of(e, Id, Label))]);

    public Task<AuditSourceCheck> CheckAsync(CancellationToken ct = default) =>
        Task.FromResult(new AuditSourceCheck(Id, Label, audit.VerifyCached(), null));
}

/// <summary>A bot's log on this server, in a person's or a crew's fuseraft home.</summary>
public sealed class BotFileAuditSource(string id, string label, string bot, string path, AuditWitness witness, Func<string, bool> legacyKey)
    : IAuditSource
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly ConcurrentDictionary<string, (long Length, string? Expect, WireBotAuditCheck Check)> Checked = new();

    public string  Id    => id;
    public string  Label => label;
    public string  Path  => path;

    public IEnumerable<string>? Written() => AuditFiles.Lines(path);

    public IReadOnlyList<string>? Files => [path];
    public string  Bot   => bot;
    public string  WitnessKey => AuditWitness.LogFile(path);

    public Task<IReadOnlyList<AuditRow>> PageAsync(int count, Func<AuditRow, bool> where, long? before, CancellationToken ct = default)
    {
        var found = new List<AuditRow>();
        if (count <= 0) return Task.FromResult<IReadOnlyList<AuditRow>>(found);
        foreach (var line in AuditFiles.LinesBackwards(path))
        {
            WireBotAuditEntry? e;
            try { e = JsonSerializer.Deserialize<WireBotAuditEntry>(line, Json); }
            catch (JsonException) { continue; }
            if (e is null || (before is { } b && e.Seq >= b)) continue;
            var row = AuditRow.Of(e, id, label, bot);
            if (!where(row)) continue;
            found.Add(row);
            if (found.Count == count) break;
        }
        return Task.FromResult<IReadOnlyList<AuditRow>>(found);
    }

    /// <summary>The chain, against the head this server last saw; checked again only once the file or that head changes.</summary>
    public Task<AuditSourceCheck> CheckAsync(CancellationToken ct = default)
    {
        var key    = WitnessKey;
        var expect = witness.Head(key, legacyKey);
        long length;
        try { length = new FileInfo(path).Length; }
        catch (IOException) { length = -1; }
        if (!Checked.TryGetValue(path, out var c) || c.Length != length || c.Expect != expect)
        {
            c = (length, expect, AuditChain.Verify(AuditFiles.Lines(path), expect) with { Bot = bot });
            Checked[path] = c;
        }
        witness.Saw(key, c.Check);
        return Task.FromResult(new AuditSourceCheck(id, label, c.Check, key));
    }
}

/// <summary>A bot's log on a daemon, read over its HTTP API: the last 500 lines, which is all it serves at once.</summary>
public sealed class DaemonBotAuditSource(DaemonBots daemons, WebUser user, Guid daemon, string daemonName, string bot, AuditWitness witness)
    : IAuditSource
{
    private WireBotAudit? _audit;

    public string  Id    => $"bot:daemon:{daemonName}:{bot}";
    public string  Label => $"{bot} · on {daemonName}";
    public IEnumerable<string>? Written() => null;

    public IReadOnlyList<string>? Files => null;
    public string  WitnessKey => AuditWitness.Remote(daemon, bot);

    private async Task<WireBotAudit> AuditAsync(CancellationToken ct)
    {
        if (_audit is not null) return _audit;
        _audit = await daemons.AuditAsync(user, daemon, bot, witness.Head(WitnessKey), ct);
        witness.Saw(WitnessKey, _audit.Check);
        return _audit;
    }

    public async Task<IReadOnlyList<AuditRow>> PageAsync(int count, Func<AuditRow, bool> where, long? before, CancellationToken ct = default)
    {
        WireBotAudit audit;
        try { audit = await AuditAsync(ct); }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException) { return []; }
        return [.. audit.Entries.AsEnumerable().Reverse()
            .Where(e => before is not { } b || e.Seq < b)
            .Select(e => AuditRow.Of(e, Id, Label, bot))
            .Where(where)
            .Take(count)];
    }

    public async Task<AuditSourceCheck> CheckAsync(CancellationToken ct = default)
    {
        try { return new AuditSourceCheck(Id, Label, (await AuditAsync(ct)).Check, WitnessKey); }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException)
        {
            return new AuditSourceCheck(Id, Label, new WireBotAuditCheck { Bot = bot, Intact = false, Problem = $"Couldn't read it: {ex.Message}" }, null);
        }
    }
}

/// <summary>Finds the audit logs a person may read: every one for an admin, and a crew's for its owners.</summary>
public sealed class AuditSources(ServerAudit audit, UserStore users, CrewStore crews, DaemonBots daemonBots, AuditWitness witness)
{
    /// <summary>The server's log, every bot's on this server, and those on each connected daemon <paramref name="admin"/> may use.</summary>
    public async Task<IReadOnlyList<IAuditSource>> AllAsync(WebUser admin, CancellationToken ct = default)
    {
        if (!admin.IsAdmin) throw new UnauthorizedAccessException("Only an admin reads every audit log.");
        List<IAuditSource> sources = [.. OnDisk()];
        try
        {
            foreach (var machine in await daemonBots.ListAsync(admin, ct))
                foreach (var bot in machine.Bots?.Bots ?? [])
                    sources.Add(new DaemonBotAuditSource(daemonBots, admin, machine.Daemon.Id, machine.Daemon.Endpoint.Name, bot.Name, witness));
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException) { }
        return sources;
    }

    /// <summary>The server's log and every bot's log on this server: those whose heads a checkpoint sends.</summary>
    public IReadOnlyList<IAuditSource> OnDisk()
    {
        List<IAuditSource> sources = [new ServerAuditSource(audit)];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var user in users.All)
        {
            var projects = AuditFiles.BotLogs(user.Home).ToList();
            var names = projects.Count == 0 ? [] : ProjectNames(user.WorkspaceRoots);
            foreach (var (slug, bot, path) in projects)
                if (seen.Add(Path.GetFullPath(path)))
                    sources.Add(new BotFileAuditSource($"bot:user:{user.UserName}:{slug}/{bot}",
                        $"{bot} · {user.UserName} · {AuditFiles.ProjectName(user.Home, slug) ?? names.GetValueOrDefault(slug) ?? Shorten(slug)}", bot, path,
                        witness, k => AuditWitness.IsLocal(k, slug, bot)));
        }
        foreach (var crew in crews.All())
            sources.AddRange(CrewBots(crew).Where(s => seen.Add(Path.GetFullPath(s.Path))));
        return sources;
    }

    /// <summary>A crew's changes from the server's log, and its bots' logs.</summary>
    public IReadOnlyList<IAuditSource> Crew(string crewId)
    {
        var crew = crews.Find(crewId) ?? throw new InvalidOperationException("No such crew.");
        var scope = CrewStore.Scope(crew.Id);
        return [new ServerAuditSource(audit, e => e.Scope == scope, $"crew {crew.Name}"), .. CrewBots(crew)];
    }

    /// <summary>
    /// The folder name of each project a person is likely to have bots in, by the CLI's folder name for it: their
    /// workspace roots and the folders directly in them. The CLI's name can't be turned back into a path.
    /// </summary>
    internal static Dictionary<string, string> ProjectNames(IEnumerable<string> roots)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var root in roots)
        {
            IEnumerable<string> candidates = [root];
            try { candidates = candidates.Concat(Directory.EnumerateDirectories(root).Take(500)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            foreach (var dir in candidates)
                names.TryAdd(AuditFiles.ProjectSlug(dir), Path.GetFileName(Path.TrimEndingDirectorySeparator(dir)) is { Length: > 0 } n ? n : dir);
        }
        return names;
    }

    /// <summary>The end of a long folder name, which is the project's own name more often than its start.</summary>
    internal static string Shorten(string slug) => slug.Length <= 32 ? slug : "…" + slug[^31..];

    private IEnumerable<BotFileAuditSource> CrewBots(Crew crew) =>
        AuditFiles.BotLogs(crews.Home(crew.Id)).Select(b =>
            new BotFileAuditSource($"bot:crew:{crew.Id}:{b.Slug}/{b.Bot}", $"{b.Bot} · crew {crew.Name}", b.Bot, b.Path, witness,
                k => k == AuditWitness.Crew(crew.Id, b.Bot)));
}
