using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Backups;

/// <summary><c>Fuseraft:Backups</c>: where backups are written. A path, not a browser setting, since it can be anywhere the server can write.</summary>
public sealed class BackupOptions
{
    /// <summary>Where backups go; another disk or a mounted share keeps them when this one fails. Default: <c>backups</c> in the data directory.</summary>
    public string? Directory { get; set; }

    /// <summary>The environment variable whose value encrypts scheduled backups, instead of one saved from the Backups page.</summary>
    public const string PassphraseVariable = "FUSERAFT_WEB_BACKUP_PASSPHRASE";
}

public enum BackupFrequency { Daily, Weekly }

/// <summary>The schedule an admin set on the Backups page; the passphrase is kept encrypted with the server's keys.</summary>
public sealed class BackupSchedule
{
    public bool Enabled { get; set; }
    public BackupFrequency Frequency { get; set; } = BackupFrequency.Daily;
    /// <summary>The hour, UTC, it runs at.</summary>
    public int Hour { get; set; } = 3;
    /// <summary>The day a weekly backup runs on.</summary>
    public DayOfWeek Day { get; set; } = DayOfWeek.Sunday;
    /// <summary>How many scheduled backups to keep; older ones are deleted. Backups made by hand are kept.</summary>
    public int Keep { get; set; } = 7;
    public bool IncludeWorkspaces { get; set; }
    public string? ProtectedPassphrase { get; set; }
    public DateTimeOffset? LastRun { get; set; }
    public string? LastError { get; set; }

    /// <summary>The latest time a backup was due at or before <paramref name="now"/>.</summary>
    public DateTimeOffset LastSlot(DateTimeOffset now)
    {
        var slot = new DateTimeOffset(now.UtcDateTime.Date.AddHours(Math.Clamp(Hour, 0, 23)), TimeSpan.Zero);
        if (Frequency == BackupFrequency.Weekly)
            slot = slot.AddDays(-(((int)slot.DayOfWeek - (int)Day + 7) % 7));
        if (slot > now) slot = slot.AddDays(Frequency == BackupFrequency.Weekly ? -7 : -1);
        return slot;
    }

    /// <summary>Whether a backup is due: on, and none ran since the last time one was due.</summary>
    public bool Due(DateTimeOffset now) => Enabled && (LastRun is not { } last || last < LastSlot(now));
}

/// <summary>A backup file in the backups folder.</summary>
public sealed record BackupFile(string Name, long Size, DateTimeOffset Created, bool Scheduled);

/// <summary>What a backup holds, written into it as <c>manifest.json</c>.</summary>
public sealed record BackupManifest
{
    public string Product { get; init; } = "fuseraft Command";
    public int Format { get; init; } = 1;
    public string WebVersion { get; init; } = "";
    public DateTimeOffset Created { get; init; }
    public string? CreatedBy { get; init; }
    /// <summary>The data directory it was taken from, so paths in it can be moved to a new one on restore.</summary>
    public string DataDirectory { get; init; } = "";
    /// <summary>The first account's fuseraft home, when it's outside the data directory and so stored as <c>first-home/</c>.</summary>
    public string? FirstHome { get; init; }
    public bool IncludesWorkspaces { get; init; }
    public string? CliInUse { get; init; }
    public int Accounts { get; init; }
    public int Files { get; init; }
    public long Bytes { get; init; }
}

/// <summary>
/// Encrypted backups of everything the server keeps: its data directory (accounts, sign-in keys, audit log, daemons,
/// crews, everyone's fuseraft homes) and the first account's fuseraft home, made by hand or on a schedule. A restore is
/// checked and unpacked beside the data, then swapped in at the next start, before anything reads it; the data it
/// replaces is kept. Installed CLI versions and running chats' relays aren't included.
/// </summary>
public sealed class BackupService(IOptions<WebOptions> web, IOptions<BackupOptions> options, IDataProtectionProvider protection,
    ServerAudit audit, ManagedCli cli, UserStore users, ILogger<BackupService> log)
{
    public const string Extension = ".fcbak";
    public const string StagingDir = ".restore-staging";
    public const string PendingFile = "restore-pending.json";
    public const string BeforeRestorePrefix = ".before-restore-";
    private const string ScheduledPrefix = "scheduled-";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly IDataProtector _protector = protection.CreateProtector("fuseraft-web.backups.v1");
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly Lock _lock = new();

    public event Action? Changed;

    /// <summary>The first account's fuseraft home; tests point it somewhere temporary.</summary>
    internal string FirstHome { get; init; } = FuseraftHome.Root;

    /// <summary>This server's version, which a backup mustn't be newer than; tests set one, since a development build has none.</summary>
    internal string WebVersion { get; init; } = SystemInfo.WebVersion;

    private string Data => web.Value.ResolvedDataDirectory;

    public string Folder => string.IsNullOrWhiteSpace(options.Value.Directory)
        ? Path.Combine(Data, "backups")
        : Path.GetFullPath(Environment.ExpandEnvironmentVariables(options.Value.Directory.Trim()));

    private string SchedulePath => Path.Combine(Data, "backup-schedule.json");

    /// <summary>Whether scheduled backups take their passphrase from <see cref="BackupOptions.PassphraseVariable"/>.</summary>
    public static bool PassphraseFromEnvironment => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(BackupOptions.PassphraseVariable));

    // ── Listing ─────────────────────────────────────────────────────────────

    public IReadOnlyList<BackupFile> List()
    {
        if (!Directory.Exists(Folder)) return [];
        return [.. new DirectoryInfo(Folder).EnumerateFiles("*" + Extension)
            .Select(f => new BackupFile(f.Name, f.Length, new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero), f.Name.StartsWith(ScheduledPrefix, StringComparison.Ordinal)))
            .OrderByDescending(f => f.Created)];
    }

    /// <summary>The full path of a backup by its name, refusing anything but a file directly in the backups folder.</summary>
    public string? PathOf(string name)
    {
        if (string.IsNullOrEmpty(name) || name != Path.GetFileName(name) || !name.EndsWith(Extension, StringComparison.Ordinal)
            || name.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))) return null;
        var path = Path.Combine(Folder, name);
        return File.Exists(path) ? path : null;
    }

    public void Delete(string name, AuditActor by)
    {
        var path = PathOf(name) ?? throw new BackupException("That backup is gone.");
        File.Delete(path);
        audit.Record(AuditEvents.System, AuditEvents.BackupDeleted, by, name);
        Changed?.Invoke();
    }

    // ── Making one ──────────────────────────────────────────────────────────

    /// <summary>Writes a backup into the backups folder and returns it.</summary>
    public async Task<BackupFile> CreateAsync(string passphrase, bool includeWorkspaces, AuditActor by, bool scheduled = false,
        CancellationToken ct = default)
    {
        if (BackupCrypto.PassphraseProblem(passphrase) is { } problem) throw new BackupException(problem);
        if (!await _busy.WaitAsync(0, ct)) throw new BackupException("A backup or restore is already running. Try again when it's done.");
        var name = $"{(scheduled ? ScheduledPrefix : "")}fuseraft-command-{DateTime.UtcNow:yyyy-MM-dd-HHmmss}{Extension}";
        var path = Path.Combine(Folder, name);
        var partial = path + ".partial";
        try
        {
            Directory.CreateDirectory(Folder);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var manifest = await Task.Run(() => Write(partial, passphrase, includeWorkspaces, by), ct);
            File.Move(partial, path);
            var info = new FileInfo(path);
            log.LogInformation("{Actor} made backup {Name}: {Files} files, {Bytes} bytes.", by.Name, name, manifest.Files, info.Length);
            audit.Record(AuditEvents.System, AuditEvents.BackupCreated, by, name,
                $"{manifest.Files} files, {manifest.Accounts} account(s){(includeWorkspaces ? ", with workspaces" : "")}");
            Changed?.Invoke();
            return new BackupFile(name, info.Length, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero), scheduled);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BackupException)
        {
            try { File.Delete(partial); } catch (IOException) { }
            audit.Record(AuditEvents.System, AuditEvents.BackupFailed, by, name, ex.Message, outcome: "failed");
            throw ex as BackupException ?? new BackupException($"The backup couldn't be written: {ex.Message}");
        }
        finally { _busy.Release(); }
    }

    private BackupManifest Write(string path, string passphrase, bool includeWorkspaces, AuditActor by)
    {
        var firstHome = FirstHome;
        var firstHomeOutside = Directory.Exists(firstHome) && !IsUnder(firstHome, Data);
        var entries = Gather(includeWorkspaces, firstHomeOutside ? firstHome : null).ToList();
        var manifest = new BackupManifest
        {
            WebVersion = SystemInfo.WebVersion,
            Created = DateTimeOffset.UtcNow,
            CreatedBy = by.Name,
            DataDirectory = Data,
            FirstHome = firstHomeOutside ? firstHome : null,
            IncludesWorkspaces = includeWorkspaces,
            CliInUse = cli.Active?.ToString(),
            Accounts = users.All.Count,
            Files = entries.Count,
            Bytes = entries.Sum(e => e.Size),
        };
        using var file = File.Create(path);
        using (var sealing = BackupCrypto.Encrypt(file, passphrase, SystemInfo.WebVersion))
        using (var gzip = new GZipStream(sealing, CompressionLevel.Optimal))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Pax))
        {
            AddBytes(tar, "manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
            foreach (var (source, entry, _) in entries)
            {
                // Each file is read whole: the stores replace theirs atomically, so a copy is never half one version.
                byte[] bytes;
                try { bytes = File.ReadAllBytes(source); }
                catch (FileNotFoundException) { continue; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A socket or a file the server can't read: there's nothing of it to restore.
                    log.LogWarning("The backup left out {File}: {Error}", source, ex.Message);
                    continue;
                }
                if (Path.GetFileName(source).StartsWith("audit", StringComparison.Ordinal) && source.EndsWith(".jsonl", StringComparison.Ordinal))
                    bytes = UpToLastLine(bytes);
                AddBytes(tar, entry, bytes);
            }
        }
        return manifest;
    }

    /// <summary>The files a backup holds, as (source, path in the archive, size).</summary>
    private IEnumerable<(string Source, string Entry, long Size)> Gather(bool includeWorkspaces, string? firstHome)
    {
        var skipTop = new HashSet<string>(StringComparer.Ordinal) { "relays", "cli", StagingDir };
        if (!includeWorkspaces) skipTop.Add("workspaces");
        foreach (var f in Walk(Data, skip: rel =>
                     rel.Split(Path.DirectorySeparatorChar)[0] is var top && (skipTop.Contains(top) || top.StartsWith(BeforeRestorePrefix, StringComparison.Ordinal))
                     || IsUnder(Path.Combine(Data, rel), Folder)))
            yield return (Path.Combine(Data, f.Rel), "data/" + f.Rel.Replace('\\', '/'), f.Size);
        if (firstHome is not null)
            foreach (var f in Walk(firstHome, skip: _ => false))
                yield return (Path.Combine(firstHome, f.Rel), "first-home/" + f.Rel.Replace('\\', '/'), f.Size);
    }

    /// <summary>Regular files under <paramref name="root"/>, skipping links, sockets and lock files, and not following links.</summary>
    private static IEnumerable<(string Rel, long Size)> Walk(string root, Func<string, bool> skip)
    {
        var pending = new Stack<string>([root]);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            IEnumerable<FileSystemInfo> items;
            try { items = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var item in items)
            {
                var rel = Path.GetRelativePath(root, item.FullName);
                if (item.LinkTarget is not null || skip(rel)) continue;
                if (item is DirectoryInfo) { pending.Push(item.FullName); continue; }
                if (item is not FileInfo file) continue;
                if (file.Name.EndsWith(".lock", StringComparison.Ordinal) || file.Name.StartsWith(".health-", StringComparison.Ordinal)
                    || file.Name.EndsWith(".partial", StringComparison.Ordinal) || file.Name.EndsWith(".sock", StringComparison.Ordinal)) continue;
                yield return (rel, file.Length);
            }
        }
    }

    private static void AddBytes(TarWriter tar, string name, byte[] bytes) =>
        tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name)
        {
            DataStream = new MemoryStream(bytes),
            Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            ModificationTime = DateTimeOffset.UtcNow,
        });

    private static byte[] UpToLastLine(byte[] bytes)
    {
        var end = Array.LastIndexOf(bytes, (byte)'\n');
        return end < 0 ? [] : bytes[..(end + 1)];
    }

    private static bool IsUnder(string path, string dir)
    {
        var p = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var d = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return p.StartsWith(d, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    // ── Uploading ───────────────────────────────────────────────────────────

    /// <summary>Saves an uploaded backup into the backups folder, after checking it is one.</summary>
    public async Task<BackupFile> SaveUploadAsync(Stream upload, long maxBytes, AuditActor by, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Folder);
        var name = $"uploaded-{DateTime.UtcNow:yyyy-MM-dd-HHmmss}{Extension}";
        var path = Path.Combine(Folder, name);
        try
        {
            await using (var target = File.Create(path))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await upload.ReadAsync(buffer, ct)) > 0)
                {
                    if ((total += read) > maxBytes) throw new BackupException($"That file is larger than {maxBytes / (1024 * 1024 * 1024)} GB.");
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }
            await using (var check = File.OpenRead(path)) BackupCrypto.ReadHeader(check);
        }
        catch
        {
            File.Delete(path);
            throw;
        }
        audit.Record(AuditEvents.System, AuditEvents.BackupUploaded, by, name);
        Changed?.Invoke();
        var info = new FileInfo(path);
        return new BackupFile(name, info.Length, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero), false);
    }

    // ── Restoring ───────────────────────────────────────────────────────────

    /// <summary>A restore waiting for the next start, with what it holds; null when there's none.</summary>
    public BackupManifest? Pending()
    {
        var marker = Path.Combine(Data, PendingFile);
        if (!File.Exists(marker)) return null;
        try { return JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(marker)); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Decrypts <paramref name="name"/>, checks it, and unpacks it beside the data, to be swapped in at the next start.
    /// Nothing the server uses changes until then.
    /// </summary>
    public async Task<BackupManifest> StageRestoreAsync(string name, string passphrase, AuditActor by, CancellationToken ct = default)
    {
        var path = PathOf(name) ?? throw new BackupException("That backup is gone.");
        if (!await _busy.WaitAsync(0, ct)) throw new BackupException("A backup or restore is already running. Try again when it's done.");
        var staging = Path.Combine(Data, StagingDir);
        try
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            Directory.CreateDirectory(staging);
            var manifest = await Task.Run(() => Unpack(path, passphrase, staging), ct);
            if (System.Version.TryParse(manifest.WebVersion, out var made) && System.Version.TryParse(WebVersion, out var now) && made > now)
                throw new BackupException($"That backup was made by fuseraft Command {manifest.WebVersion}, newer than this one ({WebVersion}). Upgrade first.");
            File.WriteAllText(Path.Combine(Data, PendingFile), JsonSerializer.Serialize(manifest, Json));
            audit.Record(AuditEvents.System, AuditEvents.RestoreStaged, by, name,
                $"made {manifest.Created:yyyy-MM-dd HH:mm} UTC by {manifest.CreatedBy ?? "someone"}; applied at the next start");
            Changed?.Invoke();
            return manifest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BackupException or InvalidDataException or JsonException)
        {
            try { Directory.Delete(staging, recursive: true); } catch (IOException) { }
            throw ex as BackupException ?? new BackupException($"That backup can't be restored: {ex.Message}");
        }
        finally { _busy.Release(); }
    }

    public void CancelRestore(AuditActor by)
    {
        var staging = Path.Combine(Data, StagingDir);
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        File.Delete(Path.Combine(Data, PendingFile));
        audit.Record(AuditEvents.System, AuditEvents.RestoreCancelled, by, "restore");
        Changed?.Invoke();
    }

    /// <summary>Decrypts and unpacks into <paramref name="staging"/>, refusing any entry outside it; returns the manifest.</summary>
    internal static BackupManifest Unpack(string path, string passphrase, string staging)
    {
        BackupManifest? manifest = null;
        var root = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
        using var file = File.OpenRead(path);
        using var opening = BackupCrypto.Decrypt(file, passphrase);
        using var gzip = new GZipStream(opening, CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        while (tar.GetNextEntry() is { } entry)
        {
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
            if (entry.Name == "manifest.json")
            {
                manifest = JsonSerializer.Deserialize<BackupManifest>(entry.DataStream!);
                continue;
            }
            if (!(entry.Name.StartsWith("data/", StringComparison.Ordinal) || entry.Name.StartsWith("first-home/", StringComparison.Ordinal)))
                continue;
            var target = Path.GetFullPath(Path.Combine(staging, entry.Name));
            if (!target.StartsWith(root, StringComparison.Ordinal))
                throw new BackupException("That backup holds a file outside the data directory; it won't be restored.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var output = File.Create(target);
            entry.DataStream?.CopyTo(output);
        }
        return manifest ?? throw new BackupException("That backup has no manifest.");
    }

    /// <summary>
    /// At startup, before anything reads the data directory: swaps a staged restore in. The data it replaces moves to
    /// <c>.before-restore-&lt;time&gt;/</c>, the first account's home likewise, and paths that named the backup's data
    /// directory or first home are moved to this server's. Returns what it did, for the log, or null with none pending.
    /// </summary>
    public static string? ApplyPendingRestore(string data, string firstHome, string? backupsFolder)
    {
        var marker = Path.Combine(data, PendingFile);
        var staging = Path.Combine(data, StagingDir);
        if (!File.Exists(marker)) return null;
        if (!Directory.Exists(Path.Combine(staging, "data")))
        {
            File.Delete(marker);
            return "A restore was pending but its unpacked files are gone; nothing was restored.";
        }
        var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(marker))!;
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        var before = Path.Combine(data, BeforeRestorePrefix + stamp);
        Directory.CreateDirectory(before);
        // The backups stay where they are, in the default folder or a configured one, and so do installed CLI versions.
        var keep = new HashSet<string>(StringComparer.Ordinal) { StagingDir, PendingFile, "cli", "backups", Path.GetFileName(before) };
        foreach (var item in new DirectoryInfo(data).EnumerateFileSystemInfos())
        {
            if (keep.Contains(item.Name) || item.Name.StartsWith(BeforeRestorePrefix, StringComparison.Ordinal)) continue;
            if (backupsFolder is not null && IsUnder(item.FullName, backupsFolder)) continue;
            Move(item, Path.Combine(before, item.Name));
        }
        foreach (var item in new DirectoryInfo(Path.Combine(staging, "data")).EnumerateFileSystemInfos())
            if (!keep.Contains(item.Name)) Move(item, Path.Combine(data, item.Name));

        var restoredFirstHome = Path.Combine(staging, "first-home");
        if (manifest.FirstHome is not null && Directory.Exists(restoredFirstHome) && !IsUnder(firstHome, data))
        {
            if (Directory.Exists(firstHome)) Directory.Move(firstHome, Path.Combine(before, "first-home"));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(firstHome))!);
            Directory.Move(restoredFirstHome, firstHome);
        }
        MovePaths(Path.Combine(data, "users.json"), manifest, data, firstHome);
        Directory.Delete(staging, recursive: true);
        File.Delete(marker);
        return $"Restored the backup made {manifest.Created:yyyy-MM-dd HH:mm} UTC by {manifest.CreatedBy ?? "someone"}. "
             + $"The data it replaced is in {before}; delete it once you're sure.";
    }

    private static void Move(FileSystemInfo item, string to)
    {
        if (item is DirectoryInfo d) d.MoveTo(to);
        else ((FileInfo)item).MoveTo(to);
    }

    /// <summary>Accounts' homes and workspace roots under the backup's data directory, or at its first home, move to this server's.</summary>
    internal static void MovePaths(string usersJson, BackupManifest manifest, string data, string firstHome)
    {
        if (!File.Exists(usersJson)) return;
        var oldData = manifest.DataDirectory.TrimEnd('/', '\\');
        var newData = data.TrimEnd('/', '\\');
        string Moved(string path)
        {
            if (manifest.FirstHome is { } fh && path.TrimEnd('/', '\\') == fh.TrimEnd('/', '\\')) return firstHome;
            if (oldData.Length > 0 && oldData != newData && (path == oldData || path.StartsWith(oldData + "/", StringComparison.Ordinal) || path.StartsWith(oldData + "\\", StringComparison.Ordinal)))
                return newData + path[oldData.Length..];
            return path;
        }
        var users = JsonNode.Parse(File.ReadAllText(usersJson))?.AsArray();
        if (users is null) return;
        foreach (var u in users.OfType<JsonObject>())
        {
            foreach (var key in new[] { "Home", "home" })
                if (u[key]?.GetValue<string>() is { } home) u[key] = Moved(home);
            foreach (var key in new[] { "WorkspaceRoots", "workspaceRoots" })
                if (u[key] is JsonArray roots)
                    for (var i = 0; i < roots.Count; i++)
                        if (roots[i]?.GetValue<string>() is { } r) roots[i] = Moved(r);
        }
        File.WriteAllText(usersJson, users.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    // ── Schedule ────────────────────────────────────────────────────────────

    public BackupSchedule Schedule()
    {
        lock (_lock)
        {
            try { return File.Exists(SchedulePath) ? JsonSerializer.Deserialize<BackupSchedule>(File.ReadAllText(SchedulePath)) ?? new() : new(); }
            catch (JsonException) { return new(); }
        }
    }

    /// <summary>Saves the schedule; a new <paramref name="passphrase"/> replaces the saved one, null keeps it.</summary>
    public void SaveSchedule(BackupSchedule schedule, string? passphrase, AuditActor by)
    {
        if (schedule.Keep is < 1 or > 365) throw new BackupException("Keep between 1 and 365 scheduled backups.");
        if (schedule.Hour is < 0 or > 23) throw new BackupException("Pick an hour from 0 to 23.");
        var current = Schedule();
        schedule.ProtectedPassphrase = current.ProtectedPassphrase;
        schedule.LastRun = current.LastRun;
        schedule.LastError = current.LastError;
        if (!string.IsNullOrEmpty(passphrase))
        {
            if (BackupCrypto.PassphraseProblem(passphrase) is { } problem) throw new BackupException(problem);
            schedule.ProtectedPassphrase = _protector.Protect(passphrase);
        }
        if (schedule.Enabled && schedule.ProtectedPassphrase is null && !PassphraseFromEnvironment)
            throw new BackupException("Set a passphrase for scheduled backups first.");
        WriteSchedule(schedule);
        audit.Record(AuditEvents.System, AuditEvents.BackupScheduleChanged, by, "backup schedule",
            schedule.Enabled ? $"{schedule.Frequency.ToString().ToLowerInvariant()} at {schedule.Hour:00}:00 UTC, keep {schedule.Keep}" : "off");
        Changed?.Invoke();
    }

    private void WriteSchedule(BackupSchedule schedule)
    {
        lock (_lock)
        {
            var tmp = SchedulePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(schedule, Json));
            File.Move(tmp, SchedulePath, overwrite: true);
        }
    }

    /// <summary>Makes a scheduled backup if one is due, then deletes the oldest beyond the number to keep.</summary>
    public async Task RunScheduleAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        var schedule = Schedule();
        if (!schedule.Due(now)) return;
        var passphrase = Environment.GetEnvironmentVariable(BackupOptions.PassphraseVariable);
        try
        {
            if (string.IsNullOrEmpty(passphrase))
                passphrase = schedule.ProtectedPassphrase is { } p ? _protector.Unprotect(p)
                    : throw new BackupException("No passphrase is set for scheduled backups.");
            await CreateAsync(passphrase, schedule.IncludeWorkspaces, AuditActor.System, scheduled: true, ct);
            schedule.LastError = null;
            foreach (var old in List().Where(f => f.Scheduled).Skip(schedule.Keep))
            {
                File.Delete(Path.Combine(Folder, old.Name));
                audit.Record(AuditEvents.System, AuditEvents.BackupDeleted, AuditActor.System, old.Name, $"keeping the newest {schedule.Keep}");
            }
        }
        catch (Exception ex) when (ex is BackupException or System.Security.Cryptography.CryptographicException or IOException)
        {
            schedule.LastError = ex is System.Security.Cryptography.CryptographicException
                ? "The saved passphrase can't be read (were the server's keys replaced?). Set it again."
                : ex.Message;
            log.LogError("The scheduled backup failed: {Error}", schedule.LastError);
        }
        schedule.LastRun = now;
        var saved = Schedule();
        saved.LastRun = schedule.LastRun;
        saved.LastError = schedule.LastError;
        WriteSchedule(saved);
        Changed?.Invoke();
    }
}

/// <summary>Checks once a minute whether a scheduled backup is due.</summary>
public sealed class BackupTicker(BackupService backups, ILogger<BackupTicker> log) : BackgroundService
{
    internal static TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await backups.RunScheduleAsync(DateTimeOffset.UtcNow, stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "The backup schedule check failed."); }
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}
