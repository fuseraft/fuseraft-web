using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Cli;

/// <summary>A CLI version installed in the data directory, and whether it's the one running.</summary>
public sealed record InstalledCli(Version Version, string Path, bool Active);

/// <summary>
/// fuseraft CLI versions admins install from the System page. Each lives in <c>&lt;data&gt;/cli/&lt;version&gt;/</c> and is
/// installed only after its release's signature (<see cref="SigstoreVerifier"/>), its archive's checksum, its version and
/// its protocol check out. The CLI the install came with (<see cref="FuseraftCliOptions.Binary"/>) is the floor: nothing
/// older is installed, and a managed version that falls behind it, as after a newer image, gives way to it.
/// Running chats and sessions keep the process they started with; new ones use the CLI in use now.
/// </summary>
public class ManagedCli(IOptions<FuseraftCliOptions> cli, IOptions<CliUpdateOptions> options, IOptions<WebOptions> web,
    ICliReleaseSource releases, ServerAudit audit, ILogger<ManagedCli> log)
{
    public const string Repository = "fuseraft/fuseraft-cli";
    private const long MaxArchiveBytes = 512L * 1024 * 1024;
    private const long MaxSmallFileBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly SemaphoreSlim _installing = new(1, 1);
    private readonly object _lock = new();
    private SigstoreTrustRoot? _root;

    private sealed record State(string? Active, string? Previous);

    /// <summary>Raised after the CLI in use changes, or a version is installed or removed.</summary>
    public event Action? Changed;

    /// <summary>Whether admins may install and switch versions (<c>Fuseraft:Cli:Updates</c>).</summary>
    public bool Enabled => options.Value.Updates;

    /// <summary>This machine's archive platform; null where fuseraft publishes none.</summary>
    public virtual string? Rid => GitHubCliReleases.CurrentRid();

    public string Root => Path.Combine(web.Value.ResolvedDataDirectory, "cli");
    private string StatePath => Path.Combine(Root, "active.json");
    // Named for the platform the archives are for: a .exe in the Windows ones.
    private string ExeName => Rid?.StartsWith("win", StringComparison.Ordinal) == true ? "fuseraft.exe" : "fuseraft";

    /// <summary>The CLI the install came with, as <c>fuseraft --version</c> reported it at startup.</summary>
    public CliInfo Bundled { get; private set; } = new(null, null, null);

    /// <summary>The managed version in use; null when the bundled CLI is.</summary>
    public Version? Active { get; private set; }

    /// <summary>The CLI in use before the last switch, for going back; null means the bundled one.</summary>
    public Version? Previous { get; private set; }

    /// <summary>Reads which CLI is in use, after asking the bundled one its version. Call once at startup.</summary>
    public async Task InitializeAsync()
    {
        Bundled = Health.Find(cli.Value.Binary) is { } path ? await VersionOfAsync(path) : new(null, null, null);
        var state = ReadState();
        Previous = Version.TryParse(state.Previous, out var p) ? p : null;
        if (!Version.TryParse(state.Active, out var active)) return;
        if (!Enabled)
        {
            log.LogWarning("fuseraft CLI {Version} was in use, but Fuseraft:Cli:Updates is off, so the bundled CLI runs instead.", active);
            return;
        }
        if (!File.Exists(BinaryOf(active)))
        {
            log.LogWarning("fuseraft CLI {Version} was in use but is gone from {Dir}; the bundled CLI runs instead.", active, Root);
            Use(null, Previous, AuditActor.System, record: false);
            return;
        }
        if (Bundled.Version is { } floor && active < floor)
        {
            log.LogInformation("The bundled fuseraft CLI {Bundled} is newer than {Active}, which was in use; it runs instead.", floor, active);
            Use(null, active, AuditActor.System, record: true, why: $"the bundled CLI {floor} is newer");
            return;
        }
        Active = active;
        cli.Value.Managed = BinaryOf(active);
    }

    /// <summary>The versions installed here, newest first.</summary>
    public IReadOnlyList<InstalledCli> Installed()
    {
        if (!Directory.Exists(Root)) return [];
        return [.. Directory.EnumerateDirectories(Root)
            .Select(d => Version.TryParse(Path.GetFileName(d), out var v) && v.Build >= 0 && File.Exists(BinaryOf(v)) ? v : null)
            .OfType<Version>()
            .OrderByDescending(v => v)
            .Select(v => new InstalledCli(v, BinaryOf(v), v == Active))];
    }

    /// <summary>Releases that can be installed here: not older than the bundled CLI, with an archive for this platform.</summary>
    public async Task<IReadOnlyList<CliRelease>> AvailableAsync(CancellationToken ct = default)
    {
        if (Rid is not { } rid) return [];
        var all = await releases.ListAsync(ct);
        return [.. all.Where(r => Allowed(r.Version) && r.Assets.ContainsKey(CliRelease.ArchiveName(r.Version, rid))
                                   && r.Assets.ContainsKey("SHA256SUMS") && r.Assets.ContainsKey("SHA256SUMS.sigstore.json"))];
    }

    /// <summary>Whether <paramref name="version"/> may run here: not older than the bundled CLI.</summary>
    public bool Allowed(Version version) => Bundled.Version is not { } floor || version >= floor;

    /// <summary>Downloads, checks and installs <paramref name="version"/>, then uses it.</summary>
    public async Task InstallAsync(Version version, AuditActor by, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        Guard(version);
        var rid = Rid ?? throw new CliUpdateException("fuseraft publishes no CLI for this platform.");
        var release = (await releases.ListAsync(ct)).FirstOrDefault(r => r.Version == version)
            ?? throw new CliUpdateException($"fuseraft {version} isn't a published release.");
        var archiveName = CliRelease.ArchiveName(version, rid);
        Uri Asset(string name) => release.Assets.TryGetValue(name, out var u) ? u
            : throw new CliUpdateException($"fuseraft {version} has no {name}, so it can't be checked.");

        await WithStagingAsync(version, by, async staging =>
        {
            progress?.Report("Downloading the checksums and their signature…");
            var sums = Path.Combine(staging, "SHA256SUMS");
            var bundle = Path.Combine(staging, "SHA256SUMS.sigstore.json");
            await releases.DownloadAsync(Asset("SHA256SUMS"), sums, MaxSmallFileBytes, ct);
            await releases.DownloadAsync(Asset("SHA256SUMS.sigstore.json"), bundle, MaxSmallFileBytes, ct);
            CheckSignature(version, await File.ReadAllBytesAsync(sums, ct), await File.ReadAllTextAsync(bundle, ct));
            progress?.Report($"Downloading {archiveName}…");
            var archive = Path.Combine(staging, archiveName);
            await releases.DownloadAsync(Asset(archiveName), archive, MaxArchiveBytes, ct);
            await InstallCheckedAsync(version, staging, archive, archiveName, await File.ReadAllBytesAsync(sums, ct), progress, ct);
        }, ct);
        log.LogInformation("{Actor} installed fuseraft CLI {Version}.", by.Name, version);
        audit.Record(AuditEvents.System, AuditEvents.CliInstalled, by, $"fuseraft {version}", "signature, checksum and protocol checked");
        Use(version, by);
    }

    /// <summary>
    /// Installs a release from files an admin uploaded, for a server that can't reach GitHub: the archive, its release's
    /// SHA256SUMS and SHA256SUMS.sigstore.json, checked exactly as a download is. Then uses it.
    /// </summary>
    public async Task InstallUploadedAsync(string archiveName, Stream archive, Stream sums, Stream bundle, AuditActor by,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var rid = Rid ?? throw new CliUpdateException("fuseraft publishes no CLI for this platform.");
        var version = VersionFromArchiveName(archiveName, rid);
        Guard(version);
        await WithStagingAsync(version, by, async staging =>
        {
            var sumsBytes = await ReadSmallAsync(sums, "SHA256SUMS", ct);
            var bundleText = System.Text.Encoding.UTF8.GetString(await ReadSmallAsync(bundle, "SHA256SUMS.sigstore.json", ct));
            CheckSignature(version, sumsBytes, bundleText);
            var path = Path.Combine(staging, archiveName);
            await using (var target = File.Create(path))
                await CopyLimitedAsync(archive, target, MaxArchiveBytes, ct);
            await InstallCheckedAsync(version, staging, path, archiveName, sumsBytes, progress, ct);
        }, ct);
        log.LogInformation("{Actor} installed fuseraft CLI {Version} from uploaded files.", by.Name, version);
        audit.Record(AuditEvents.System, AuditEvents.CliInstalled, by, $"fuseraft {version}", "uploaded; signature, checksum and protocol checked");
        Use(version, by);
    }

    /// <summary>Runs <paramref name="version"/> from now on; null runs the bundled CLI.</summary>
    public void Use(Version? version, AuditActor by)
    {
        if (!Enabled) throw new CliUpdateException("Switching the CLI is turned off on this server (Fuseraft:Cli:Updates).");
        if (version is not null)
        {
            if (!Allowed(version))
                throw new CliUpdateException($"fuseraft {version} is older than the bundled CLI {Bundled.Version}, so it can't run here.");
            if (!File.Exists(BinaryOf(version))) throw new CliUpdateException($"fuseraft {version} isn't installed.");
        }
        if (version == Active) return;
        Use(version, Active, by, record: true);
    }

    /// <summary>Deletes an installed version that isn't in use.</summary>
    public void Remove(Version version, AuditActor by)
    {
        if (!Enabled) throw new CliUpdateException("Removing CLI versions is turned off on this server (Fuseraft:Cli:Updates).");
        if (version == Active) throw new CliUpdateException($"fuseraft {version} is in use. Switch to another version first.");
        var dir = Path.Combine(Root, version.ToString());
        if (!Directory.Exists(dir)) return;
        Directory.Delete(dir, recursive: true);
        lock (_lock)
            if (Previous == version) { Previous = null; WriteState(); }
        audit.Record(AuditEvents.System, AuditEvents.CliRemoved, by, $"fuseraft {version}");
        Changed?.Invoke();
    }

    private void Use(Version? version, Version? previous, AuditActor by, bool record, string? why = null)
    {
        lock (_lock)
        {
            Active = version;
            Previous = previous;
            cli.Value.Managed = version is null ? null : BinaryOf(version);
            WriteState();
        }
        if (record)
            audit.Record(AuditEvents.System, AuditEvents.CliSwitched, by,
                version is null ? $"bundled fuseraft {Bundled.Version}" : $"fuseraft {version}",
                why ?? (previous is null ? "from the bundled CLI" : $"from fuseraft {previous}"));
        Changed?.Invoke();
    }

    private void Guard(Version version)
    {
        if (!Enabled) throw new CliUpdateException("Installing CLI versions is turned off on this server (Fuseraft:Cli:Updates).");
        if (!Allowed(version))
            throw new CliUpdateException($"fuseraft {version} is older than the bundled CLI {Bundled.Version}, so it can't be installed here.");
        if (File.Exists(BinaryOf(version))) throw new CliUpdateException($"fuseraft {version} is already installed.");
    }

    /// <summary>One install at a time, in a staging folder that's removed however it ends; a failure is logged and audited.</summary>
    private async Task WithStagingAsync(Version version, AuditActor by, Func<string, Task> work, CancellationToken ct)
    {
        if (!await _installing.WaitAsync(0, ct)) throw new CliUpdateException("Another CLI install is running. Try again when it's done.");
        var staging = Path.Combine(Root, $".staging-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(staging);
            await work(staging);
        }
        catch (Exception ex) when (ex is CliUpdateException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            audit.Record(AuditEvents.System, AuditEvents.CliInstallFailed, by, $"fuseraft {version}", ex.Message, outcome: "failed");
            if (ex is CliUpdateException) throw;
            throw new CliUpdateException($"Couldn't install fuseraft {version}: {ex.Message}");
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            _installing.Release();
        }
    }

    /// <summary>Throws unless <paramref name="bundle"/> signs <paramref name="sums"/> for this release; overridden in tests.</summary>
    protected virtual void CheckSignature(Version version, byte[] sums, string bundle)
    {
        _root ??= options.Value.TrustedRoot is { Length: > 0 } file
            ? SigstoreTrustRoot.Parse(File.ReadAllText(file))
            : SigstoreTrustRoot.Public;
        SigstoreVerifier.Verify(sums, bundle, _root, Repository, $"v{version}");
    }

    /// <summary>The archive matches the signed checksums, holds a fuseraft that says it's this version and speaks our protocol.</summary>
    private async Task InstallCheckedAsync(Version version, string staging, string archive, string archiveName, byte[] sums,
        IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report("Checking the archive against the signed checksums…");
        var expected = ChecksumFor(sums, archiveName)
            ?? throw new CliUpdateException($"The signed SHA256SUMS doesn't list {archiveName}.");
        string actual;
        await using (var file = File.OpenRead(archive))
            actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new CliUpdateException($"{archiveName} doesn't match its signed checksum; it may have been changed or cut short.");

        var bin = Path.Combine(staging, "bin");
        Directory.CreateDirectory(bin);
        var exe = Path.Combine(bin, ExeName);
        Extract(archive, exe);

        progress?.Report("Checking the new CLI runs and speaks this server's protocol…");
        var reported = await VersionOfAsync(exe);
        if (reported.Version != version)
            throw new CliUpdateException($"The archive's fuseraft says it's {reported.Version?.ToString() ?? "no readable version"}, not {version}.");
        await CheckProtocolAsync(exe, staging, ct);

        var dir = Path.Combine(Root, version.ToString());
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.Move(bin, dir);
    }

    /// <summary>The SHA-256 a <c>sha256sum</c> listing gives <paramref name="name"/>.</summary>
    internal static string? ChecksumFor(byte[] sums, string name)
    {
        foreach (var line in System.Text.Encoding.UTF8.GetString(sums).Split('\n'))
        {
            var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].TrimStart('*').Trim() == name && parts[0].Length == 64) return parts[0];
        }
        return null;
    }

    /// <summary>Writes only the archive's top-level fuseraft executable to <paramref name="target"/>; nothing else is unpacked.</summary>
    internal static void Extract(string archive, string target)
    {
        var name = Path.GetFileName(target);
        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(archive);
            var entry = zip.Entries.FirstOrDefault(e => e.FullName == name)
                ?? throw new CliUpdateException($"The archive has no {name}.");
            entry.ExtractToFile(target);
        }
        else
        {
            using var file = File.OpenRead(archive);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var tar = new TarReader(gzip);
            while (tar.GetNextEntry() is { } entry)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
                if (entry.Name.TrimStart('.', '/') != name) continue;
                using (var output = File.Create(target))
                    entry.DataStream?.CopyTo(output);
                break;
            }
            if (!File.Exists(target)) throw new CliUpdateException($"The archive has no {name}.");
        }
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }

    /// <summary><c>fuseraft-1.56.0-linux-x64.tar.gz</c>'s version, refusing another platform's archive.</summary>
    internal static Version VersionFromArchiveName(string archiveName, string rid)
    {
        var name = Path.GetFileName(archiveName);
        if (name.StartsWith("fuseraft-", StringComparison.Ordinal)
            && Version.TryParse(name["fuseraft-".Length..].Split('-')[0], out var v) && v.Build >= 0
            && name == CliRelease.ArchiveName(v, rid))
            return v;
        throw new CliUpdateException($"{name} isn't a fuseraft CLI archive for this server ({CliRelease.ArchiveName(new Version(1, 2, 3), rid).Replace("1.2.3", "<version>")}).");
    }

    /// <summary>Runs <c>--version</c>; overridden in tests.</summary>
    protected virtual async Task<CliInfo> VersionOfAsync(string path)
    {
        var (_, stdout) = await RunAsync(path, ["--version"], null);
        return SystemInfo.Parse(path, stdout);
    }

    /// <summary>Runs <c>plugins --json</c> in an empty home and checks the protocol version it answers with; overridden in tests.</summary>
    protected virtual async Task CheckProtocolAsync(string exe, string staging, CancellationToken ct)
    {
        var home = Path.Combine(staging, "home");
        Directory.CreateDirectory(home);
        var (exit, stdout) = await RunAsync(exe, ["plugins", "--json"], new() { ["HOME"] = home, ["FUSERAFT_HOME"] = Path.Combine(home, ".fuseraft") });
        var line = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        try
        {
            using var doc = JsonDocument.Parse(line ?? "");
            FuseraftCli.CheckVersion(doc.RootElement);
        }
        catch (JsonException)
        {
            throw new CliUpdateException($"The new fuseraft didn't answer in the wire protocol (exit {exit}).");
        }
        catch (FuseraftCliException ex)
        {
            throw new CliUpdateException(ex.Message);
        }
    }

    private static async Task<(int Exit, string Stdout)> RunAsync(string exe, string[] args, Dictionary<string, string>? env)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (env is not null)
        {
            psi.Environment.Clear();
            foreach (var name in new[] { "PATH", "TMPDIR", "LANG", "SystemRoot", "TEMP", "TMP" })
                if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value) psi.Environment[name] = value;
            foreach (var (k, v) in env) psi.Environment[k] = v;
        }
        try
        {
            using var p = Process.Start(psi)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var stdout = p.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = p.StandardError.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            return (p.ExitCode, await stdout);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or OperationCanceledException or IOException)
        {
            throw new CliUpdateException($"The fuseraft CLI at {exe} wouldn't run: {ex.Message}");
        }
    }

    private static async Task<byte[]> ReadSmallAsync(Stream stream, string name, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        try { await CopyLimitedAsync(stream, buffer, MaxSmallFileBytes, ct); }
        catch (CliUpdateException) { throw new CliUpdateException($"That {name} is too large to be one."); }
        return buffer.ToArray();
    }

    private static async Task CopyLimitedAsync(Stream source, Stream target, long max, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (total > max) throw new CliUpdateException($"The file is larger than {max / (1024 * 1024)} MB.");
            await target.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }

    private string BinaryOf(Version version) => Path.Combine(Root, version.ToString(), ExeName);

    private State ReadState()
    {
        try { return File.Exists(StatePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) ?? new(null, null) : new(null, null); }
        catch (JsonException) { return new(null, null); }
    }

    private void WriteState()
    {
        Directory.CreateDirectory(Root);
        var tmp = StatePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new State(Active?.ToString(), Previous?.ToString()), Json));
        File.Move(tmp, StatePath, overwrite: true);
    }
}
