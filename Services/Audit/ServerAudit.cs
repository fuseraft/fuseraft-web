using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using fuseraft.Web.Models;
using fuseraft.Web.Services.Users;
using Microsoft.Extensions.Logging.Abstractions;

namespace fuseraft.Web.Services.Audit;

/// <summary>What the server's audit log records, by category.</summary>
public static class AuditEvents
{
    public const string Auth   = "auth";
    public const string User   = "user";
    public const string Invite   = "invite";
    public const string Approval = "approval";
    public const string Settings = "settings";
    public const string Crew     = "crew";
    public const string Daemon   = "daemon";
    public const string Audit    = "audit";
    /// <summary>A bot's own log, as the CLI writes it; not written by this server.</summary>
    public const string Bot      = "bot";
    /// <summary>The server itself: which fuseraft CLI it runs, backups and restores.</summary>
    public const string System   = "system";

    public static readonly string[] Categories = [Auth, User, Invite, Approval, Settings, Crew, Daemon, Audit, Bot, System];

    public const string SignIn       = "signIn";
    public const string SignInFailed = "signInFailed";
    public const string SignOut      = "signOut";
    public const string SignUpFailed = "signUpFailed";

    public const string UserCreated           = "userCreated";
    public const string UserDeleted           = "userDeleted";
    public const string Renamed               = "renamed";
    public const string AdminGranted          = "adminGranted";
    public const string AdminRevoked          = "adminRevoked";
    public const string UserDisabled          = "userDisabled";
    public const string UserEnabled           = "userEnabled";
    public const string PasswordChanged       = "passwordChanged";
    public const string LoginLinked           = "loginLinked";
    public const string LoginUnlinked         = "loginUnlinked";
    public const string EmailChanged          = "emailChanged";
    public const string WorkspaceRootsChanged = "workspaceRootsChanged";
    public const string HomeChanged           = "homeChanged";
    public const string PasswordChangeFailed  = "passwordChangeFailed";
    public const string TwoStepEnabled        = "twoStepEnabled";
    public const string TwoStepRemoved        = "twoStepRemoved";
    public const string RecoveryCodesMade     = "recoveryCodesMade";
    public const string ThemesAllowed         = "themesAllowed";
    public const string ThemesDisallowed      = "themesDisallowed";
    public const string ThemeSaved            = "themeSaved";
    public const string ThemeShared           = "themeShared";
    public const string ThemeUnshared         = "themeUnshared";
    public const string ThemeDeleted          = "themeDeleted";
    public const string ThemeDefaultSet       = "themeDefaultSet";

    public const string InviteCreated  = "inviteCreated";
    public const string InviteRevoked  = "inviteRevoked";
    public const string InviteRedeemed = "inviteRedeemed";

    public const string Approved  = "approved";
    public const string Denied    = "denied";
    public const string Cancelled = "cancelled";

    public const string SettingChanged        = "settingChanged";
    public const string ModelProfileSaved     = "modelProfileSaved";
    public const string ModelProfileDeleted   = "modelProfileDeleted";
    public const string McpServerAdded        = "mcpServerAdded";
    public const string McpServerChanged      = "mcpServerChanged";
    public const string McpServerRemoved      = "mcpServerRemoved";
    public const string WebhookAdded          = "webhookAdded";
    public const string WebhookChanged        = "webhookChanged";
    public const string WebhookRemoved        = "webhookRemoved";
    public const string ScheduledJobAdded     = "scheduledJobAdded";
    public const string ScheduledJobChanged   = "scheduledJobChanged";
    public const string ScheduledJobRemoved   = "scheduledJobRemoved";

    public const string CrewCreated       = "crewCreated";
    public const string CrewDeleted       = "crewDeleted";
    public const string MemberAdded       = "memberAdded";
    public const string MemberRoleChanged = "memberRoleChanged";
    public const string MemberRemoved     = "memberRemoved";
    public const string CrewModelSet      = "crewModelSet";
    public const string BotRemoved        = "botRemoved";
    public const string WorkQueued        = "workQueued";
    public const string WorkAnswered      = "workAnswered";
    public const string WorkCancelled     = "workCancelled";
    public const string WorkRetried       = "workRetried";

    public const string DaemonAdded        = "daemonAdded";
    public const string DaemonRemoved      = "daemonRemoved";
    public const string DaemonConnected    = "daemonConnected";
    public const string DaemonDisconnected = "daemonDisconnected";
    public const string DaemonUsersChanged = "daemonUsersChanged";

    public const string CliInstalled     = "cliInstalled";
    public const string CliInstallFailed = "cliInstallFailed";
    public const string CliSwitched      = "cliSwitched";
    public const string CliRemoved       = "cliRemoved";
    public const string ConfigExported   = "configExported";
    public const string ConfigImported   = "configImported";
    public const string BackupCreated    = "backupCreated";
    public const string BackupFailed     = "backupFailed";
    public const string BackupDeleted    = "backupDeleted";
    public const string BackupUploaded   = "backupUploaded";
    public const string BackupDownloaded = "backupDownloaded";
    public const string BackupScheduleChanged = "backupScheduleChanged";
    public const string RestoreStaged    = "restoreStaged";
    public const string RestoreCancelled = "restoreCancelled";
    public const string RestoreApplied   = "restoreApplied";
    public const string ServerRestarted  = "serverRestarted";

    public const string Exported = "exported";
    public const string Pruned   = "pruned";
    public const string SettingsChanged = "auditSettingsChanged";

    /// <summary>How someone reached the server, in words.</summary>
    public static string ViaLabel(string? via) => via switch
    {
        "password" => "password",
        "oidc"     => "single sign-on",
        "web"      => "web",
        "cli"      => "shell command",
        "system"   => "the server",
        "rules"    => "its rules",
        "wake"     => "a wake",
        "chat"     => "a chat",
        "person"   => "a person",
        _          => via ?? "",
    };

    /// <summary>An event in words, for a person reading the log; one not listed is shown as it is.</summary>
    public static string Label(string evt) => evt switch
    {
        SignIn                => "Signed in",
        SignInFailed          => "Sign-in failed",
        SignOut               => "Signed out",
        SignUpFailed          => "Sign-up refused",
        UserCreated           => "Account created",
        UserDeleted           => "Account removed",
        Renamed               => "Renamed",
        AdminGranted          => "Made an admin",
        AdminRevoked          => "No longer an admin",
        UserDisabled          => "Account disabled",
        UserEnabled           => "Account enabled",
        PasswordChanged       => "Password changed",
        PasswordChangeFailed  => "Password change refused",
        TwoStepEnabled        => "Two-step sign-in on",
        TwoStepRemoved        => "Two-step sign-in off",
        RecoveryCodesMade     => "Recovery codes made",
        ThemesAllowed         => "Allowed to make themes",
        ThemesDisallowed      => "No longer allowed to make themes",
        ThemeSaved            => "Theme saved",
        ThemeShared           => "Theme shared",
        ThemeUnshared         => "Theme no longer shared",
        ThemeDeleted          => "Theme deleted",
        ThemeDefaultSet       => "Default theme set",
        LoginLinked           => "Sign-on linked",
        LoginUnlinked         => "Sign-on unlinked",
        EmailChanged          => "Email changed",
        WorkspaceRootsChanged => "Workspace roots changed",
        HomeChanged           => "Home changed",
        InviteCreated         => "Invite created",
        InviteRevoked         => "Invite revoked",
        InviteRedeemed        => "Invite used",
        Approved              => "Approved",
        Denied                => "Denied",
        Cancelled             => "Cancelled",
        SettingChanged        => "Setting changed",
        ModelProfileSaved     => "Model profile saved",
        ModelProfileDeleted   => "Model profile removed",
        McpServerAdded        => "MCP server added",
        McpServerChanged      => "MCP server changed",
        McpServerRemoved      => "MCP server removed",
        WebhookAdded          => "Webhook added",
        WebhookChanged        => "Webhook changed",
        WebhookRemoved        => "Webhook removed",
        ScheduledJobAdded     => "Scheduled job added",
        ScheduledJobChanged   => "Scheduled job changed",
        ScheduledJobRemoved   => "Scheduled job removed",
        CrewCreated           => "Crew created",
        CrewDeleted           => "Crew removed",
        MemberAdded           => "Member added",
        MemberRoleChanged     => "Member's role changed",
        MemberRemoved         => "Member removed",
        CrewModelSet          => "Crew model set",
        BotRemoved            => "Bot removed",
        WorkQueued            => "Work queued",
        WorkAnswered          => "Work answered",
        WorkCancelled         => "Work cancelled",
        WorkRetried           => "Work retried",
        DaemonAdded           => "Daemon added",
        DaemonRemoved         => "Daemon removed",
        DaemonConnected       => "Daemon connected",
        DaemonDisconnected    => "Daemon disconnected",
        DaemonUsersChanged    => "Daemon users changed",
        CliInstalled          => "CLI installed",
        CliInstallFailed      => "CLI install failed",
        CliSwitched           => "CLI switched",
        CliRemoved            => "CLI removed",
        ConfigExported        => "Configuration exported",
        ConfigImported        => "Configuration imported",
        BackupCreated         => "Backup made",
        BackupFailed          => "Backup failed",
        BackupDeleted         => "Backup deleted",
        BackupUploaded        => "Backup uploaded",
        BackupDownloaded      => "Backup downloaded",
        BackupScheduleChanged => "Backup schedule changed",
        RestoreStaged         => "Restore ready",
        RestoreCancelled      => "Restore cancelled",
        RestoreApplied        => "Restored from a backup",
        ServerRestarted       => "Server restarted",
        Exported              => "Log exported",
        Pruned                => "Old log files deleted",
        SettingsChanged       => "Audit settings changed",
        "wake"                => "Woke",
        "wakeEnd"             => "Wake ended",
        "teamRun"             => "Ran a team",
        "teamRunEnd"          => "Team run ended",
        "allowed"             => "Allowed",
        "asked"               => "Asked",
        "refused"             => "Refused",
        "answered"            => "Answered",
        "enabled"             => "Enabled",
        "paused"              => "Paused",
        "resumed"             => "Resumed",
        "message"             => "Messaged",
        _                     => evt,
    };
}

/// <summary>Who did something, and how they reached the server.</summary>
/// <param name="Via"><c>web</c>, <c>password</c>, <c>oidc</c>, <c>cli</c> (the <c>users</c> and <c>invites</c> commands) or <c>system</c>.</param>
public sealed record AuditActor(string? UserId, string Name, string Via, string? Address = null)
{
    public static AuditActor Of(WebUser user, string via, string? address = null) => new(user.Id, user.UserName, via, address);

    /// <summary>Someone not signed in, such as a sign-in attempt.</summary>
    public static AuditActor Visitor(string via, string? address) => new(null, "anonymous", via, address);

    /// <summary>The OS account running <c>fuseraft-web users</c> or <c>invites</c>.</summary>
    public static AuditActor Shell => new(null, Environment.UserName, "cli");

    public static AuditActor System { get; } = new(null, "fuseraft-web", "system");

    public static string? AddressOf(HttpContext? http) => AddressOf(http?.Connection.RemoteIpAddress);

    public static string? AddressOf(IPAddress? ip) => ip is null ? null : (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
}

/// <summary>One line of the server's audit log.</summary>
public sealed record ServerAuditEntry
{
    public long           Seq      { get; init; }
    public DateTimeOffset At       { get; init; }
    public string         Category { get; init; } = "";
    public string         Event    { get; init; } = "";
    /// <summary><c>ok</c>, <c>failed</c> or <c>denied</c>.</summary>
    public string         Outcome  { get; init; } = "ok";
    public string?        ActorId  { get; init; }
    public string?        Actor    { get; init; }
    public string?        Via      { get; init; }
    public string?        Address  { get; init; }
    public string?        Target   { get; init; }
    public string?        Detail   { get; init; }
    /// <summary>What the event belongs to, for views of one part: <c>crew:&lt;id&gt;</c>.</summary>
    public string?        Scope    { get; init; }
    /// <summary>For <c>pruned</c>: the last line deleted and its hash, which the first line kept chains on from.</summary>
    public long?          PrunedTo   { get; init; }
    public string?        PrunedHead { get; init; }
    public string         Prev     { get; init; } = "";
    public string         Hash     { get; init; } = "";
}

/// <summary>
/// This server's own audit log, <c>audit.jsonl</c> in the data directory: sign-ins and what people change, chained like
/// the bot audit logs (<see cref="AuditChain"/>). The <c>users</c> and <c>invites</c> commands write to it from another
/// process, so appends hold a lock file. An entry that can't be written yet is kept in memory and tried again, in order.
/// Never write a secret here: passwords, keys, codes and tokens stay out.
/// </summary>
/// <param name="rotateBytes">Start a new file once the current one is this big; 0 never does.</param>
/// <param name="groupReadable">Make the files readable by the server account's group, for a log forwarder.</param>
/// <param name="config">The settings in force, read at each write so an admin's change applies at once; overrides the two above.</param>
public sealed class ServerAudit(string path, bool recordAddresses = true, ILogger<ServerAudit>? log = null, long rotateBytes = 0,
    bool groupReadable = false, AuditConfig? config = null) : IDisposable
{
    private bool RecordAddresses => config?.Current.RecordAddresses ?? recordAddresses;
    private long RotateBytes => config is { } c ? (long)c.Current.RotateMb * 1024 * 1024 : rotateBytes;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy   = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly ILogger _log = log ?? NullLogger<ServerAudit>.Instance;
    private int _failed;

    private sealed class Pending(ServerAuditEntry entry)
    {
        public ServerAuditEntry Entry { get; set; } = entry;
        public bool Tried   { get; set; }
        public bool Written { get; set; }
    }

    private const int BatchSize = 200;

    // Entries not on disk yet, oldest first; locked by itself, and changed at the front only while holding _writing.
    private readonly List<Pending> _queue = [];
    private readonly object _writing = new();
    private bool   _failing;
    private bool   _disposed;
    private Timer? _retry;

    public string Path => path;

    /// <summary>Every file's size together, which changes with every entry: a cheap key for something read from it.</summary>
    public long Length => Files().Sum(f => new FileInfo(f).Length);

    /// <summary>The log in <c>Fuseraft:Audit:Directory</c>, or else <paramref name="web"/>'s data directory, written with <paramref name="config"/>'s settings.</summary>
    public static ServerAudit For(WebOptions web, AuditConfig config, ILogger<ServerAudit>? log = null) =>
        new(System.IO.Path.Combine(web.Audit.ResolvedDirectory(web), "audit.jsonl"), log: log, groupReadable: web.Audit.GroupReadable, config: config);

    private string Folder => System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!;

    /// <summary>The finished files, oldest first, named <c>audit-&lt;date&gt;-&lt;first line&gt;.jsonl</c>; the newest lines are in <see cref="Path"/>.</summary>
    public IReadOnlyList<AuditSegment> Segments()
    {
        if (!Directory.Exists(Folder)) return [];
        var found = new List<AuditSegment>();
        foreach (var file in Directory.EnumerateFiles(Folder, "audit-*.jsonl"))
            if (AuditSegment.FirstSeqOf(file) is { } first)
                found.Add(new AuditSegment(file, first));
        return [.. found.OrderBy(s => s.FirstSeq)];
    }

    /// <summary>Every file of the log, oldest first, the current one last.</summary>
    public IReadOnlyList<string> Files()
    {
        List<string> files = [.. Segments().Select(s => s.Path)];
        if (File.Exists(path)) files.Add(path);
        return files;
    }

    /// <summary>Raised after each entry this process writes; the commands' entries, from another process, aren't.</summary>
    public event Action<ServerAuditEntry>? Recorded;

    /// <summary>How many entries are kept in memory until the log can be written.</summary>
    public int Waiting { get { lock (_queue) return _queue.Count; } }

    internal int MaxWaiting { get; init; } = 10_000;
    internal TimeSpan RetryEvery { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How many entries this process lost since it started, because too many were waiting already.</summary>
    public int FailedWrites => Volatile.Read(ref _failed);

    /// <summary>Tests set the clock.</summary>
    internal Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    /// <summary>
    /// Records one event, chained to the last. Never throws: a log that can't be written mustn't stop a sign-in. Null when
    /// it isn't on disk yet, or (<see cref="FailedWrites"/>) is lost.
    /// </summary>
    /// <param name="withAddress">Overrides the setting for this line.</param>
    public ServerAuditEntry? Record(string category, string evt, AuditActor by, string? target = null, string? detail = null,
        string outcome = "ok", string? scope = null, bool? withAddress = null)
    {
        WebMetrics.Audited(category, evt, outcome);
        return Write(new ServerAuditEntry
        {
            Category = category, Event = evt, Outcome = outcome,
            ActorId = by.UserId, Actor = by.Name, Via = by.Via, Address = (withAddress ?? RecordAddresses) ? by.Address : null,
            Target = target, Detail = Clip(detail), Scope = scope,
        });
    }

    /// <param name="keep">Try again later if it can't be written now.</param>
    private ServerAuditEntry? Write(ServerAuditEntry entry, bool keep = true)
    {
        var item = new Pending(entry with { At = Now() });
        lock (_queue)
        {
            if (_queue.Count >= MaxWaiting)
            {
                Interlocked.Increment(ref _failed);
                _log.LogError("Lost {Event}: {Count} entries are already waiting for the audit log {Path}", entry.Event, _queue.Count, path);
                return null;
            }
            _queue.Add(item);
        }
        List<ServerAuditEntry> written = [];
        lock (_writing)
        {
            // Whoever wrote or tried the entries ahead of this one did it too.
            while (!item.Tried) WriteBatch(written);
            if (!item.Written && !keep) lock (_queue) _queue.Remove(item);
        }
        Announce(written);
        return item.Written ? item.Entry : null;
    }

    /// <summary>Writes the entries that are waiting. False if some still are.</summary>
    public bool Flush()
    {
        List<ServerAuditEntry> written = [];
        lock (_writing)
            while (Waiting > 0 && WriteBatch(written)) { }
        Announce(written);
        return Waiting == 0;
    }

    // Called holding _writing. Adds what it wrote to written.
    private bool WriteBatch(List<ServerAuditEntry> written)
    {
        List<Pending> batch;
        lock (_queue) batch = [.. _queue.Take(BatchSize)];
        var entries = new List<ServerAuditEntry>(batch.Count);
        try
        {
            using var _ = Lock(_failing ? TimeSpan.Zero : TimeSpan.FromSeconds(10));
            var (seq, prev) = Tail();
            if (RotateBytes is var limit && limit > 0 && File.Exists(path) && new FileInfo(path).Length >= limit) Rotate();
            var text = new StringBuilder();
            foreach (var item in batch)
            {
                var entry = item.Entry with { Seq = ++seq, Prev = prev, Hash = "" };
                (var line, prev) = AuditChain.Seal(JsonSerializer.Serialize(entry, Json));
                entries.Add(entry with { Hash = prev });
                text.Append(line).Append('\n');
            }
            Append(Encoding.UTF8.GetBytes(text.ToString()));
        }
        catch (Exception ex)
        {
            int waiting;
            lock (_queue)
            {
                foreach (var item in _queue) item.Tried = true;
                waiting = _queue.Count;
            }
            if (!_failing) _log.LogError(ex, "Couldn't write to the audit log {Path}; keeping {Count} entries to try again", path, waiting);
            _failing = true;
            if (!_disposed) (_retry ??= new Timer(_ => Flush())).Change(RetryEvery, Timeout.InfiniteTimeSpan);
            return false;
        }
        for (var i = 0; i < batch.Count; i++)
        {
            batch[i].Entry = entries[i];
            batch[i].Tried = batch[i].Written = true;
        }
        lock (_queue) _queue.RemoveRange(0, batch.Count);
        written.AddRange(entries);
        if (_failing) _log.LogInformation("The audit log {Path} can be written again", path);
        _failing = false;
        return true;
    }

    private void Append(byte[] lines)
    {
        var created = !File.Exists(path);
        // Unbuffered, so nothing is left for Dispose to write after a failure.
        using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 0))
        {
            var start = stream.Length;
            try
            {
                stream.Write(lines);
                stream.Flush(flushToDisk: true);
            }
            catch
            {
                // A full disk can take part of it; they're all written again later.
                try { stream.SetLength(start); } catch (IOException) { }
                throw;
            }
        }
        if (created && !OperatingSystem.IsWindows())
            try { File.SetUnixFileMode(path, UnixMode()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.LogWarning(ex, "Couldn't set the mode of {Path}", path); }
    }

    private void Announce(List<ServerAuditEntry> written)
    {
        foreach (var entry in written)
            try { Recorded?.Invoke(entry); }
            catch (Exception ex) { _log.LogWarning(ex, "A listener to the audit log failed"); }
    }

    /// <summary>Tries a last time to write what's waiting.</summary>
    public void Dispose()
    {
        lock (_writing)
        {
            if (_disposed) return;
            _disposed = true;
            _failing  = false; // worth waiting for the lock once more
            _retry?.Dispose();
        }
        if (!Flush()) _log.LogError("Lost {Count} entries that couldn't be written to the audit log {Path} before stopping", Waiting, path);
    }

    /// <summary>The whole log, oldest first. Lines that don't parse are skipped here; <see cref="Verify"/> reports them.</summary>
    public IReadOnlyList<ServerAuditEntry> Read()
    {
        var entries = new List<ServerAuditEntry>();
        foreach (var line in Lines())
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try { if (JsonSerializer.Deserialize<ServerAuditEntry>(line, Json) is { } e) entries.Add(e); }
            catch (JsonException) { }
        }
        return entries;
    }

    /// <summary>
    /// The newest <paramref name="count"/> entries that <paramref name="where"/> accepts, newest first, reading back from
    /// the end of the file so a long log costs only as much as is read.
    /// </summary>
    /// <param name="before">Only entries before this sequence number, to page back from the last one shown.</param>
    public IReadOnlyList<ServerAuditEntry> Recent(int count, Func<ServerAuditEntry, bool>? where = null, long? before = null)
    {
        var found = new List<ServerAuditEntry>();
        if (count <= 0) return found;
        foreach (var line in LinesBackwards())
        {
            ServerAuditEntry? e;
            try { e = JsonSerializer.Deserialize<ServerAuditEntry>(line, Json); }
            catch (JsonException) { continue; }
            if (e is null || (before is { } b && e.Seq >= b) || where?.Invoke(e) == false) continue;
            found.Add(e);
            if (found.Count == count) break;
        }
        return found;
    }

    /// <summary>
    /// An account's own recent sign-ins and changes, newest first, for its Account page: what it signed in or tried to,
    /// what was tried in its name, and what was changed about it, by it or by an admin.
    /// </summary>
    public IReadOnlyList<ServerAuditEntry> ActivityOf(string userId, string userName, int count = 15) =>
        Recent(count, e =>
            (e.Category == AuditEvents.Auth && (e.ActorId == userId || string.Equals(e.Target, userName, StringComparison.OrdinalIgnoreCase))) ||
            (e.Category == AuditEvents.User && string.Equals(e.Target, userName, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The lines <paramref name="where"/> accepts, as written and oldest first, for an export.</summary>
    public IEnumerable<string> Lines(Func<ServerAuditEntry, bool>? where = null)
    {
        foreach (var line in Files().SelectMany(AuditFiles.Lines))
        {
            if (where is not null)
            {
                ServerAuditEntry? e;
                try { e = JsonSerializer.Deserialize<ServerAuditEntry>(line, Json); }
                catch (JsonException) { continue; }
                if (e is null || !where(e)) continue;
            }
            yield return line;
        }
    }

    private (long Length, WireBotAuditCheck Check)? _checked;

    /// <summary><see cref="Verify"/>, again only once the log has grown, since a page asks on every visit.</summary>
    public WireBotAuditCheck VerifyCached()
    {
        var length = Length;
        if (_checked is { } c && c.Length == length) return c.Check;
        var check = Verify();
        _checked = (length, check);
        return check;
    }

    /// <summary>
    /// Checks the chain through every file. A log whose first lines were deleted (<see cref="Prune"/>) is checked from the
    /// first line kept, which must chain on from the head its <c>pruned</c> line recorded.
    /// </summary>
    public WireBotAuditCheck Verify(string? expectedHead = null)
    {
        if (Lines().FirstOrDefault() is not { } first)
            return new WireBotAuditCheck { Intact = expectedHead is null, Problem = expectedHead is null ? null : "There's no audit log." };
        (long, string)? start = null;
        ServerAuditEntry? head = null;
        try { head = JsonSerializer.Deserialize<ServerAuditEntry>(first, Json); }
        catch (JsonException) { }
        if (head is { Seq: > 1 })
        {
            if (!Read().Any(e => e.Event == AuditEvents.Pruned && e.PrunedTo == head.Seq - 1 && e.PrunedHead == head.Prev))
                return new WireBotAuditCheck
                {
                    Intact = false,
                    Problem = $"The log starts at line {head.Seq}, and no line in it says the ones before were deleted: it was cut short.",
                };
            start = (head.Seq - 1, head.Prev);
        }
        return AuditChain.Verify(Lines(), expectedHead, start);
    }

    /// <summary>
    /// Deletes <paramref name="segment"/> and every older file, after recording which lines went and the hash of the last,
    /// so the log still checks from the first line kept. The current file can't be deleted. Returns why not, or null.
    /// </summary>
    public string? Prune(string segment, AuditActor by)
    {
        var segments = Segments();
        var index = segments.ToList().FindIndex(s => string.Equals(s.Path, System.IO.Path.GetFullPath(segment), StringComparison.Ordinal)
                                                    || s.Name == segment);
        if (index < 0) return "There's no such finished file.";
        var gone = segments.Take(index + 1).ToList();
        if (AuditFiles.LinesBackwards(gone[^1].Path).FirstOrDefault() is not { } lastLine) return "That file is empty.";
        ServerAuditEntry? last;
        try { last = JsonSerializer.Deserialize<ServerAuditEntry>(lastLine, Json); }
        catch (JsonException) { last = null; }
        if (last is null) return "That file's last line can't be read, so the lines kept couldn't be checked afterwards.";
        var intact = VerifyCached().Intact;
        var recorded = Write(new ServerAuditEntry
        {
            Category = AuditEvents.Audit, Event = AuditEvents.Pruned,
            ActorId = by.UserId, Actor = by.Name, Via = by.Via, Address = RecordAddresses ? by.Address : null,
            Target = $"lines {gone[0].FirstSeq}–{last.Seq}",
            Detail = Clip($"{gone.Count} file{(gone.Count == 1 ? "" : "s")} ({string.Join(", ", gone.Select(g => g.Name))}), " +
                          $"ending with head {last.Hash}{(intact ? "" : "; the log wasn't intact when they were deleted")}"),
            PrunedTo = last.Seq, PrunedHead = last.Hash,
        }, keep: false);
        if (recorded is null) return "The deletion couldn't be recorded, so nothing was deleted.";
        foreach (var g in gone)
        {
            try { File.Delete(g.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogError(ex, "Couldn't delete the old audit file {Path}", g.Path);
                return $"Couldn't delete {g.Name}: {ex.Message}";
            }
        }
        return null;
    }

    // Called holding the lock: the current file becomes a finished one, named for its first line.
    private void Rotate()
    {
        if (AuditFiles.Lines(path).FirstOrDefault() is not { } first) return;
        ServerAuditEntry? e;
        try { e = JsonSerializer.Deserialize<ServerAuditEntry>(first, Json); }
        catch (JsonException) { return; }
        if (e is null) return;
        var target = System.IO.Path.Combine(Folder, AuditSegment.NameFor(e.At, e.Seq));
        for (var n = 2; File.Exists(target); n++) target = System.IO.Path.Combine(Folder, AuditSegment.NameFor(e.At, e.Seq, n));
        File.Move(path, target);
    }

    /// <summary>
    /// Gives every file of the log the mode <c>GroupReadable</c> asks for, so turning it on or off applies to the files
    /// already there too. The server does this as it starts.
    /// </summary>
    public void ApplyFileModes()
    {
        if (OperatingSystem.IsWindows()) return;
        foreach (var file in Files())
        {
            try { File.SetUnixFileMode(file, UnixMode()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "Couldn't set the mode of {Path}", file);
            }
        }
    }

    private UnixFileMode UnixMode() =>
        UnixFileMode.UserRead | UnixFileMode.UserWrite | (groupReadable ? UnixFileMode.GroupRead : 0);

    private (long Seq, string Hash) Tail()
    {
        if (LinesBackwards().FirstOrDefault() is not { } last) return (0, AuditChain.Genesis);
        try
        {
            var e = JsonSerializer.Deserialize<ServerAuditEntry>(last, Json);
            return e is null ? (0, AuditChain.Genesis) : (e.Seq, e.Hash);
        }
        catch (JsonException)
        {
            // A torn last line: chain on from what's there, and let Verify report it.
            return (0, AuditChain.HashOf(last));
        }
    }

    /// <summary>
    /// Up to <paramref name="max"/> lines after line <paramref name="seq"/>, oldest first and as written, skipping the files
    /// that end before it: for a copy kept elsewhere that's catching up.
    /// </summary>
    public IReadOnlyList<(long Seq, string Line)> After(long seq, int max)
    {
        var files = Files();
        var found = new List<(long, string)>();
        for (var i = 0; i < files.Count && found.Count < max; i++)
        {
            if (i + 1 < files.Count && AuditFiles.Lines(files[i + 1]).Select(AuditFiles.SeqOf).FirstOrDefault() is { } next && next - 1 <= seq)
                continue;
            foreach (var line in AuditFiles.Lines(files[i]))
            {
                if (AuditFiles.SeqOf(line) is not { } n || n <= seq) continue;
                found.Add((n, line));
                if (found.Count == max) break;
            }
        }
        return found;
    }

    /// <summary>The last line's number, or 0 for an empty log.</summary>
    public long LastSeq() => LinesBackwards().Select(AuditFiles.SeqOf).FirstOrDefault(n => n is not null) ?? 0;

    /// <summary>Every line, newest first, through the files from the newest: an append or a look at the latest reads only what it needs.</summary>
    public IEnumerable<string> LinesBackwards() => Files().Reverse().SelectMany(AuditFiles.LinesBackwards);

    private static string? Clip(string? detail) => detail is { Length: > 500 } ? detail[..499] + "…" : detail;

    private FileStream Lock(TimeSpan wait)
    {
        Directory.CreateDirectory(Folder);
        var deadline = DateTime.UtcNow + wait;
        while (true)
        {
            try { return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (DateTime.UtcNow < deadline) { Thread.Sleep(10); }
        }
    }
}

/// <summary>A finished file of the server's audit log.</summary>
public sealed record AuditSegment(string Path, long FirstSeq)
{
    public string Name => System.IO.Path.GetFileName(Path);

    public static string NameFor(DateTimeOffset at, long firstSeq, int n = 1) =>
        $"audit-{at.UtcDateTime:yyyyMMdd}-{firstSeq:D10}{(n > 1 ? "-" + n : "")}.jsonl";

    /// <summary>The first line's number from a finished file's name, or null for another file.</summary>
    public static long? FirstSeqOf(string file)
    {
        var parts = System.IO.Path.GetFileNameWithoutExtension(file).Split('-');
        return parts is ["audit", { Length: 8 }, { Length: 10 } seq, ..] && long.TryParse(seq, out var n) ? n : null;
    }
}
