using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Relay;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Cli;

public sealed class FuseraftCliOptions
{
    /// <summary>The fuseraft executable: a path, or a name resolved on PATH.</summary>
    public string Binary { get; set; } = "fuseraft";

    /// <summary>A CLI an admin installed from the System page, which runs instead of <see cref="Binary"/>; set by <see cref="ManagedCli"/>.</summary>
    internal string? Managed { get; set; }

    /// <summary>The executable every command runs: the managed CLI when one is in use, else <see cref="Binary"/>.</summary>
    public string Effective => Managed ?? Binary;
}

/// <summary><c>Fuseraft:Cli</c>: whether admins can install fuseraft CLI releases from the System page, and from where.</summary>
public sealed class CliUpdateOptions
{
    /// <summary>Let admins install, switch and remove CLI versions. Turn it off to run only the CLI the install came with.</summary>
    public bool Updates { get; set; } = true;

    /// <summary>The GitHub releases API listing fuseraft CLI releases; a mirror can serve the same files.</summary>
    public string ReleasesUrl { get; set; } = "https://api.github.com/repos/fuseraft/fuseraft-cli/releases?per_page=30";

    /// <summary>A Sigstore <c>trusted_root.json</c> to check signatures against instead of the built-in one.</summary>
    public string? TrustedRoot { get; set; }
}

public sealed class FuseraftCliException(string message) : Exception(message);

/// <summary>A running fuseraft process speaking the JSONL bridge (<c>run --bridge</c>, <c>repl --vscode</c>).</summary>
public interface IBridgeProcess : IDisposable
{
    TextReader Output { get; }
    TextWriter Input  { get; }
    /// <summary>The last lines the process wrote to stderr, for explaining an unexpected exit.</summary>
    string StderrTail { get; }
    Task<int> WaitForExitAsync();
    void Kill();
}

/// <summary>
/// The server's only way to reach fuseraft: it runs the CLI and speaks its wire protocol
/// (docs/protocol.md in fuseraft-cli) rather than linking fuseraft's assemblies. Sessions and chats run through
/// relays (<see cref="RelayHost"/>) so they outlive the server.
/// </summary>
public class FuseraftCli(IOptions<FuseraftCliOptions> options, IOptions<WebOptions>? web = null, Mcp.McpServerStore? mcp = null,
    Sandbox.Sandbox? sandbox = null)
{
    private readonly RelayLauncher? _relays = web is null ? null : new RelayLauncher(web.Value.ResolvedDataDirectory);

    /// <summary>The protocol version this server was built against.</summary>
    public const int ProtocolVersion = 1;

    internal static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private string Binary => Health.Find(options.Value.Effective) ?? options.Value.Effective;

    /// <summary>The <c>FUSERAFT_HOME</c> every command runs against; null means fuseraft's own default.</summary>
    public string? Home { get; private init; }

    /// <summary>The account whose sandbox every command runs in; null when commands aren't sandboxed.</summary>
    public WebUser? SandboxedUser { get; private init; }

    /// <summary>This CLI, running every command against <paramref name="home"/>: one user's sessions, memory and schedule.</summary>
    public virtual FuseraftCli ForHome(string home) => new(options, web, mcp, sandbox) { Home = home };

    /// <summary>Variables every command this CLI runs gets, such as a crew's model key.</summary>
    public IReadOnlyDictionary<string, string>? ExtraEnvironment { get; private init; }

    /// <summary>
    /// Whether commands see none of the server's own environment, only a few harmless variables, their home as HOME and
    /// what they're given, and no MCP tokens. A sandboxed command always does; a crew's always does too.
    /// </summary>
    public bool Isolated { get; private init; }

    /// <summary>
    /// This CLI, with <paramref name="environment"/> added to every command it runs; with <paramref name="isolated"/>,
    /// nothing of the server's own environment (see <see cref="Isolated"/>).
    /// </summary>
    public virtual FuseraftCli WithEnvironment(IReadOnlyDictionary<string, string> environment, bool isolated = false) =>
        new(options, web, mcp, sandbox)
        {
            Home = Home, SandboxedUser = SandboxedUser, ExtraEnvironment = environment, Isolated = Isolated || isolated,
        };

    /// <summary>This CLI for <paramref name="user"/>: their fuseraft home, and their sandbox when they have one.</summary>
    public virtual FuseraftCli ForUser(WebUser user) =>
        sandbox?.Applies(user) == true
            ? new(options, web, mcp, sandbox) { Home = user.Home, SandboxedUser = user }
            : ForHome(user.Home);

    public async Task<List<T>> ListAsync<T>(params string[] args)
    {
        using var doc = await QueryAsync(args);
        return ParseList<T>(doc);
    }

    /// <summary>Like <see cref="ListAsync{T}(string[])"/>, with extra environment variables (such as an API key).</summary>
    public async Task<List<T>> ListAsync<T>(IReadOnlyDictionary<string, string> environment, params string[] args)
    {
        using var doc = await QueryAsync(args, environment: environment);
        return ParseList<T>(doc);
    }

    public async Task<T> ItemAsync<T>(params string[] args)
    {
        using var doc = await QueryAsync(args);
        return ParseItem<T>(doc);
    }

    /// <summary>Like <see cref="ListAsync{T}(string[])"/>, for commands that act on their working directory.</summary>
    public async Task<List<T>> ListInAsync<T>(string workingDirectory, params string[] args)
    {
        using var doc = await QueryAsync(args, workingDirectory);
        return ParseList<T>(doc);
    }

    /// <summary>Like <see cref="ItemAsync{T}"/>, for commands that act on their working directory.</summary>
    public async Task<T> ItemInAsync<T>(string workingDirectory, params string[] args)
    {
        using var doc = await QueryAsync(args, workingDirectory);
        return ParseItem<T>(doc);
    }

    /// <summary>The installed fuseraft's release (<c>fuseraft --version</c>), or null when it can't be told.</summary>
    public virtual async Task<Version?> VersionAsync()
    {
        try
        {
            var (_, stdout, _) = await ExecAsync(["--version"]);
            return ParseVersion(stdout);
        }
        catch (FuseraftCliException) { return null; }
    }

    /// <summary>The <c>major.minor.patch</c> in a <c>fuseraft 1.20.0+253d8ef</c> line.</summary>
    internal static Version? ParseVersion(string text) =>
        System.Text.RegularExpressions.Regex.Match(text, @"(\d+)\.(\d+)\.(\d+)") is { Success: true } m
            ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value))
            : null;

    /// <summary>Runs a command for its effect; a non-zero exit throws with what it printed.</summary>
    public virtual Task RunAsync(params string[] args) => RunAsync(null, args);

    /// <summary>Like <see cref="RunAsync(string[])"/>, with extra environment variables (such as a user's profile keys).</summary>
    public virtual async Task RunAsync(IReadOnlyDictionary<string, string>? environment, params string[] args)
    {
        var (exit, stdout, stderr) = await ExecAsync(args, environment: environment);
        if (exit != 0)
            throw new FuseraftCliException(FirstNonEmpty(stderr, stdout) ?? $"fuseraft {args.FirstOrDefault()} exited with code {exit}.");
    }

    /// <summary>The API key fuseraft keeps for its configured endpoint (<c>keychain --get</c>), or null when it has none.</summary>
    public virtual async Task<string?> StoredKeyAsync()
    {
        try
        {
            var (exit, stdout, _) = await ExecAsync(["keychain", "--get"]);
            return exit == 0 && stdout.Trim() is { Length: > 0 } key ? key : null;
        }
        catch (FuseraftCliException) { return null; }
    }

    /// <summary>Whether commands get the server's own environment: neither sandboxed nor isolated.</summary>
    public bool SharesServerEnvironment => SandboxedUser is null && !Isolated;

    /// <summary>
    /// One REPL chat as Markdown from <c>fuseraft sessions --export</c>: the transcript <c>/save</c> writes, with each tool
    /// call's arguments and the start of its result. Null from a fuseraft too old to export, which ignores the option and
    /// writes nothing, so the file it was asked for is what tells the two apart; a chat it can't find throws.
    /// </summary>
    public virtual async Task<string?> ExportChatAsync(string sessionId)
    {
        // Owner-only, since the transcript passes through it; gone again before this returns.
        var dir = Directory.CreateTempSubdirectory("fuseraft-export-");
        try
        {
            var file = Path.Combine(dir.FullName, "chat.md");
            var (exit, stdout, stderr) = await ExecAsync(["sessions", "--export", sessionId, "--output", file], extraBinds: [dir.FullName]);
            if (File.Exists(file))
                return await File.ReadAllTextAsync(file);
            if (exit != 0)
                throw new FuseraftCliException(Unwrapped(stderr) ?? Unwrapped(stdout) ?? $"fuseraft sessions --export exited with code {exit}.");
            return null;
        }
        finally
        {
            try { dir.Delete(recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>Like <see cref="RunAsync(string[])"/>, in <paramref name="workingDirectory"/>; returns the lines it printed to stderr.</summary>
    public Task<IReadOnlyList<string>> RunInAsync(string workingDirectory, params string[] args) =>
        RunInAsync(workingDirectory, CancellationToken.None, args);

    /// <summary>Like <see cref="RunInAsync(string, string[])"/>; cancelling kills the command and everything it started.</summary>
    public virtual async Task<IReadOnlyList<string>> RunInAsync(string workingDirectory, CancellationToken cancellationToken,
        params string[] args)
    {
        var (exit, stdout, stderr) = await ExecAsync(args, workingDirectory, cancellationToken: cancellationToken);
        if (exit != 0)
            throw new FuseraftCliException(Unwrapped(stdout) ?? Unwrapped(stderr) ?? $"fuseraft {args.FirstOrDefault()} exited with code {exit}.");
        return [.. stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    }

    /// <summary>A redirected fuseraft wraps its messages at 80 columns; this puts one back on a line, without its ✗.</summary>
    internal static string? Unwrapped(string text) =>
        string.Join(' ', text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .TrimStart('✗', ' ') is { Length: > 0 } line ? line : null;

    /// <summary>
    /// Starts a bridge process. A tagged one runs in a relay, so it keeps running if the server stops and
    /// <see cref="ReattachBridgesAsync"/> finds it again.
    /// </summary>
    public virtual async Task<IBridgeProcess> StartBridgeAsync(IEnumerable<string> args, string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environment = null, BridgeTag? tag = null)
    {
        var slot = TakeSlot();
        try
        {
            if (tag is null || _relays is null) return Counted(StartBridge(args, workingDirectory, environment), slot);

            var env = CommandEnvironment(environment);
            if (SandboxedUser is { } user)
            {
                var wrapped = sandbox!.Wrap(Binary, args, workingDirectory, user, env);
                return Counted(await _relays.StartAsync(wrapped.Command, wrapped.Args, null, wrapped.Environment, tag, onlyEnvironment: true), slot);
            }
            if (Isolated)
                return Counted(await _relays.StartAsync(Binary, args, workingDirectory, IsolatedEnvironment(env), tag, onlyEnvironment: true), slot);
            return Counted(await _relays.StartAsync(Binary, args, workingDirectory, env, tag), slot);
        }
        catch
        {
            slot?.Dispose();
            throw;
        }
    }

    /// <summary>A place among the sandboxed user's running chats and sessions, or throws when they have all they may.</summary>
    private IDisposable? TakeSlot() =>
        SandboxedUser is { } user
            ? sandbox!.TryTakeSlot(user.Id) ?? throw new FuseraftCliException(
                $"You already have {sandbox.Options.MaxRunning} chats or sessions running, as many as this server allows. Close one first.")
            : null;

    private static IBridgeProcess Counted(IBridgeProcess process, IDisposable? slot) =>
        slot is null ? process : new SlottedBridge(process, slot);

    /// <summary>Gives back its slot once the process exits or the server lets go of it.</summary>
    private sealed class SlottedBridge : IBridgeProcess
    {
        private readonly IBridgeProcess _inner;
        private readonly IDisposable _slot;

        public SlottedBridge(IBridgeProcess inner, IDisposable slot)
        {
            _inner = inner;
            _slot  = slot;
            _ = inner.WaitForExitAsync().ContinueWith(_ => slot.Dispose(), TaskScheduler.Default);
        }

        public TextReader Output => _inner.Output;
        public TextWriter Input  => _inner.Input;
        public string StderrTail => _inner.StderrTail;
        public Task<int> WaitForExitAsync() => _inner.WaitForExitAsync();
        public void Kill() => _inner.Kill();

        public void Dispose()
        {
            _inner.Dispose();
            _slot.Dispose();
        }
    }

    /// <summary>What every command this CLI runs gets in its environment besides <paramref name="extra"/>.</summary>
    private Dictionary<string, string> CommandEnvironment(IReadOnlyDictionary<string, string>? extra)
    {
        var env = new Dictionary<string, string>(McpEnvironment());
        foreach (var (k, v) in ExtraEnvironment ?? new Dictionary<string, string>()) env[k] = v;
        foreach (var (k, v) in extra ?? new Dictionary<string, string>()) env[k] = v;
        if (Home is not null)
        {
            Directory.CreateDirectory(Home);
            env["FUSERAFT_HOME"] = Home;
        }
        return env;
    }

    /// <summary>The relayed processes a previous server left running, with what each one is.</summary>
    public virtual async Task<IReadOnlyList<(BridgeTag Tag, IBridgeProcess Process)>> ReattachBridgesAsync() =>
        _relays is null ? [] : [.. (await _relays.ReattachAsync()).Select(r =>
            (r.Tag, sandbox?.Enabled == true ? Counted(r.Bridge, sandbox.TakeSlotAnyway(r.Tag.OwnerId)) : (IBridgeProcess)r.Bridge))];

    public virtual IBridgeProcess StartBridge(IEnumerable<string> args, string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var psi = StartInfo(args, workingDirectory, environment);
        try
        {
            return new BridgeProcess(Process.Start(psi)!);
        }
        catch (Exception ex)
        {
            throw new FuseraftCliException($"Could not start '{Binary}': {ex.Message}");
        }
    }

    protected virtual async Task<JsonDocument> QueryAsync(string[] args, string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var (exit, stdout, stderr) = await ExecAsync(args, workingDirectory, environment);
        var line = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        if (line is null)
            throw new FuseraftCliException(FirstNonEmpty(stderr) ?? $"fuseraft {string.Join(' ', args)} printed nothing (exit {exit}).");
        try
        {
            return JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            throw new FuseraftCliException(
                $"fuseraft {string.Join(' ', args)} didn't print JSON. The installed fuseraft may predate protocol version {ProtocolVersion}.");
        }
    }

    internal static List<T> ParseList<T>(JsonDocument doc) =>
        Unwrap(doc, "items").Deserialize<List<T>>(JsonOpts) ?? [];

    internal static T ParseItem<T>(JsonDocument doc) =>
        Unwrap(doc, "item").Deserialize<T>(JsonOpts)
        ?? throw new FuseraftCliException("fuseraft returned an empty item.");

    private static JsonElement Unwrap(JsonDocument doc, string field)
    {
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new FuseraftCliException("fuseraft printed JSON that isn't a protocol envelope.");
        CheckVersion(root);
        if (root.TryGetProperty("error", out var error))
            throw new FuseraftCliException(error.GetString() ?? "fuseraft reported an error.");
        if (!root.TryGetProperty(field, out var value))
            throw new FuseraftCliException($"fuseraft's response has no '{field}'.");
        return value;
    }

    /// <summary>Throws unless <paramref name="message"/> carries the protocol version this server speaks.</summary>
    public static void CheckVersion(JsonElement message)
    {
        if (!message.TryGetProperty("protocolVersion", out var v) || v.ValueKind != JsonValueKind.Number)
            throw new FuseraftCliException(
                $"The installed fuseraft doesn't report a protocol version. fuseraft-web needs a fuseraft that speaks protocol version {ProtocolVersion}; update it with 'fuseraft update'.");
        if (v.GetInt32() != ProtocolVersion)
            throw new FuseraftCliException(
                $"The installed fuseraft speaks protocol version {v.GetInt32()}, but this fuseraft-web speaks version {ProtocolVersion}. Install matching versions.");
    }

    /// <summary>The MCP servers added on the MCP servers page, for every fuseraft this server starts; a sandbox gets no tokens.</summary>
    private IReadOnlyDictionary<string, string> McpEnvironment() =>
        mcp?.Environment(withTokens: SandboxedUser is null && !Isolated) ?? new Dictionary<string, string>();

    // What an isolated command may keep of the server's environment: enough to find programs and run .NET, nothing that
    // could hold a secret or reach the server account's keychain, git credentials or SSH agent.
    private static readonly string[] Harmless =
    [
        "PATH", "LANG", "LC_ALL", "LC_CTYPE", "TZ", "TMPDIR", "TEMP", "TMP", "DOTNET_ROOT",
        "SystemRoot", "SystemDrive", "windir", "ComSpec", "PATHEXT", "ProgramData", "ProgramFiles", "ProgramFiles(x86)",
        "USERPROFILE", "APPDATA", "LOCALAPPDATA", "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE",
    ];

    /// <summary>The whole environment of an isolated command: <see cref="Harmless"/>, HOME, and <paramref name="env"/>.</summary>
    private Dictionary<string, string> IsolatedEnvironment(IReadOnlyDictionary<string, string> env)
    {
        var all = new Dictionary<string, string>();
        foreach (var name in Harmless)
            if (System.Environment.GetEnvironmentVariable(name) is { Length: > 0 } value) all[name] = value;
        if (Home is not null) all["HOME"] = Home;
        foreach (var (k, v) in env) all[k] = v;
        return all;
    }

    private ProcessStartInfo StartInfo(IEnumerable<string> args, string? workingDirectory,
        IReadOnlyDictionary<string, string>? environment = null, IEnumerable<string>? extraBinds = null)
    {
        var psi = new ProcessStartInfo(Binary)
        {
            RedirectStandardInput  = true,
            RedirectStandardOutput = true,
            RedirectStandardError  = true,
            UseShellExecute        = false,
        };
        if (!string.IsNullOrWhiteSpace(workingDirectory)) psi.WorkingDirectory = workingDirectory;
        foreach (var a in args) psi.ArgumentList.Add(a);
        var env = CommandEnvironment(environment);
        if (SandboxedUser is { } user)
            sandbox!.Apply(psi, user, env, extraBinds);
        else if (Isolated)
        {
            psi.Environment.Clear();
            foreach (var (k, v) in IsolatedEnvironment(env)) psi.Environment[k] = v;
        }
        else
            foreach (var (k, v) in env) psi.Environment[k] = v;
        return psi;
    }

    private async Task<(int Exit, string Stdout, string Stderr)> ExecAsync(string[] args, string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environment = null, IEnumerable<string>? extraBinds = null,
        CancellationToken cancellationToken = default)
    {
        var psi = StartInfo(args, workingDirectory, environment, extraBinds);
        psi.RedirectStandardInput = false;
        Process proc;
        try
        {
            proc = Process.Start(psi)!;
        }
        catch (Exception ex)
        {
            throw new FuseraftCliException($"Could not run '{Binary}': {ex.Message}. Set Fuseraft:Binary in appsettings.json to its path.");
        }
        using (proc)
        {
            var stdout = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var stderr = proc.StandardError.ReadToEndAsync(CancellationToken.None);
            try
            {
                await proc.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
                throw;
            }
            return (proc.ExitCode, await stdout, await stderr);
        }
    }

    private static string? FirstNonEmpty(params string[] texts) =>
        texts.Select(t => t.Trim()).FirstOrDefault(t => t.Length > 0) is { } t
            ? t.Split('\n').Last().Trim()
            : null;

    private sealed class BridgeProcess : IBridgeProcess
    {
        private const int StderrLines = 20;
        private readonly Process _proc;
        private readonly Queue<string> _stderr = new();

        public BridgeProcess(Process proc)
        {
            _proc = proc;
            _proc.StandardInput.AutoFlush = true;
            // Approval answers and user input are written from different threads; lines mustn't interleave.
            Input = TextWriter.Synchronized(_proc.StandardInput);
            _proc.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                lock (_stderr)
                {
                    _stderr.Enqueue(e.Data);
                    if (_stderr.Count > StderrLines) _stderr.Dequeue();
                }
            };
            _proc.BeginErrorReadLine();
        }

        public TextReader Output => _proc.StandardOutput;
        public TextWriter Input  { get; }

        public string StderrTail
        {
            get { lock (_stderr) return string.Join('\n', _stderr); }
        }

        public async Task<int> WaitForExitAsync()
        {
            await _proc.WaitForExitAsync();
            return _proc.ExitCode;
        }

        public void Kill()
        {
            try { _proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
        }

        public void Dispose() => _proc.Dispose();
    }
}
