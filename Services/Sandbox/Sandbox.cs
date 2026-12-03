using System.Diagnostics;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Sandbox;

/// <summary>A command rewritten to run in a sandbox: bubblewrap, its arguments, and the only environment it may see.</summary>
public sealed record SandboxedCommand(string Command, IReadOnlyList<string> Args, IReadOnlyDictionary<string, string> Environment);

/// <summary>
/// Runs a non-admin's processes in bubblewrap: the system read-only, their own fuseraft home and workspace roots
/// writable, a private <c>/tmp</c>, no network, and no view of other processes. HTTPS goes out through
/// <see cref="EgressProxy"/>, which allows only <see cref="SandboxOptions.Hosts"/>. Admins aren't sandboxed.
/// </summary>
public class Sandbox(IOptions<SandboxOptions> options)
{
    /// <summary>Where a sandbox sees the egress proxy's socket directory.</summary>
    public const string EgressMount = "/run/fuseraft-egress";
    public const string EgressSocketName = "proxy.sock";
    /// <summary>The port each sandbox's own loopback forwards to the egress proxy.</summary>
    public const int ProxyPort = 3128;

    private static readonly string[] SystemDirs = ["/usr", "/bin", "/sbin", "/lib", "/lib32", "/lib64", "/etc"];

    public SandboxOptions Options => options.Value;

    /// <summary>Finds an executable's path; tests replace it.</summary>
    internal Func<string, string> Resolver { get; init; } = ResolveExecutable;

    public virtual bool Enabled => options.Value.Enabled && !OperatingSystem.IsWindows();

    /// <summary>Whether <paramref name="user"/>'s processes run sandboxed.</summary>
    public bool Applies(WebUser? user) => Enabled && user is { IsAdmin: false };

    /// <summary>
    /// The directory holding the egress proxy's socket, outside the data directory because a Unix socket path must stay
    /// under about 100 bytes. A sandbox binds the directory, not the socket, so it sees a socket the server recreated.
    /// </summary>
    public static string EgressDirectory
    {
        get
        {
            var runtime = System.Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            return string.IsNullOrEmpty(runtime)
                ? Path.Combine(Path.GetTempPath(), $"fuseraft-web-{System.Environment.UserName}", "egress")
                : Path.Combine(runtime, "fuseraft-web", "egress");
        }
    }

    /// <summary>
    /// <paramref name="command"/> with <paramref name="args"/>, run in <paramref name="cwd"/> inside <paramref name="user"/>'s
    /// sandbox. <paramref name="environment"/> is all the sandbox sees besides its own PATH, HOME, FUSERAFT_HOME and proxy:
    /// none of the server's environment. <paramref name="extraBinds"/> are more directories it may write.
    /// </summary>
    public SandboxedCommand Wrap(string command, IEnumerable<string> args, string? cwd, WebUser user,
        IReadOnlyDictionary<string, string>? environment = null, IEnumerable<string>? extraBinds = null)
    {
        var o       = options.Value;
        var program = Resolver(command);
        var socat   = Resolver(o.Socat);
        var home    = Path.GetFullPath(user.Home);
        Directory.CreateDirectory(home);

        var a = new List<string>
        {
            "--new-session", "--unshare-all", "--hostname", "fuseraft",
            "--proc", "/proc", "--dev", "/dev", "--tmpfs", "/tmp", "--dir", "/run",
        };
        foreach (var dir in SystemDirs)
        {
            var info = new DirectoryInfo(dir);
            if (info.LinkTarget is { } target) a.AddRange(["--symlink", target, dir]);
            else if (info.Exists) a.AddRange(["--ro-bind", dir, dir]);
        }
        foreach (var file in new[] { program, socat }.Distinct())
            if (!IsUnderSystemDir(file)) a.AddRange(["--ro-bind", file, file]);

        Directory.CreateDirectory(EgressDirectory);
        a.AddRange(["--ro-bind", EgressDirectory, EgressMount]);

        a.AddRange(["--bind", home, home]);
        foreach (var dir in user.WorkspaceRoots.Concat(extraBinds ?? []).Select(Path.GetFullPath).Distinct())
        {
            if (IsUnder(home, dir)) continue;
            Directory.CreateDirectory(dir);
            a.AddRange(["--bind", dir, dir]);
        }
        a.AddRange(["--chdir", string.IsNullOrWhiteSpace(cwd) ? home : Path.GetFullPath(cwd)]);

        // The forwarder must be listening before the command first reaches for the proxy. When the command ends, everything
        // left in the sandbox is killed (kill -1 reaches only its PID namespace): bubblewrap's init waits for every process
        // in it, so the forwarder, or a server an agent started, would keep the sandbox and its output open. Not
        // --die-with-parent: that fires when the thread that started bubblewrap exits, and .NET retires idle threads.
        var hexPort = ProxyPort.ToString("X4");
        var script =
            $"ulimit -f {(long)Math.Max(1, o.MaxFileSizeMb) * 2048}; " +
            $"\"$0\" TCP-LISTEN:{ProxyPort},bind=127.0.0.1,reuseaddr,fork UNIX-CONNECT:{EgressMount}/{EgressSocketName} </dev/null >/dev/null 2>&1 & " +
            $"i=0; while [ $i -lt 250 ] && ! grep -q ':{hexPort} 00000000:0000 0A' /proc/net/tcp; do sleep 0.02; i=$((i+1)); done; " +
            "\"$@\"; status=$?; kill -KILL -1 2>/dev/null; exit $status";
        a.AddRange(["--", "/bin/sh", "-c", script, socat, program]);
        a.AddRange(args);

        var proxy = $"http://127.0.0.1:{ProxyPort}";
        var env = new Dictionary<string, string>
        {
            ["PATH"]          = string.Join(':', new[] { "/usr/local/bin", "/usr/bin", "/bin", Path.GetDirectoryName(program)! }.Distinct()),
            ["HOME"]          = home,
            ["FUSERAFT_HOME"] = home,
            ["TMPDIR"]        = "/tmp",
            ["LANG"]          = "C.UTF-8",
            ["https_proxy"]   = proxy, ["HTTPS_PROXY"] = proxy,
            ["http_proxy"]    = proxy, ["HTTP_PROXY"]  = proxy,
            ["no_proxy"]      = "localhost,127.0.0.1", ["NO_PROXY"] = "localhost,127.0.0.1",
            ["GIT_TERMINAL_PROMPT"] = "0",
        };
        foreach (var (k, v) in environment ?? new Dictionary<string, string>()) env[k] = v;

        return new SandboxedCommand(Resolver(o.Bwrap), a, env);
    }

    /// <summary>
    /// Null when sandboxing is off or works: bubblewrap and socat are installed, and a sandbox starts and has no network
    /// of its own. Otherwise what's wrong, so the server refuses to start rather than run non-admins unsandboxed.
    /// </summary>
    public async Task<string?> CheckAsync()
    {
        if (!options.Value.Enabled) return null;
        if (OperatingSystem.IsWindows()) return "sandboxing needs Linux.";

        var home = Directory.CreateTempSubdirectory("fuseraft-sandbox-check-");
        try
        {
            var probe = new WebUser { Id = "check", UserName = "check", Home = home.FullName };
            var psi = new ProcessStartInfo("/bin/sh")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            };
            // Succeeds only if the sandbox starts, its forwarder listens, and nothing but loopback has an address.
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add($"grep -q ':{ProxyPort:X4} 00000000:0000 0A' /proc/net/tcp && [ \"$(grep -vc ' lo:' /proc/net/dev)\" -le 2 ] && echo ok");
            try { Apply(psi, probe); }
            catch (Cli.FuseraftCliException ex) { return ex.Message; }

            using var proc = Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await proc.WaitForExitAsync(timeout.Token);
            if ((await stdout).Trim() == "ok") return null;
            var why = (await stderr).Trim();
            return $"a test sandbox didn't start ({(why.Length > 0 ? why : $"exit code {proc.ExitCode}")}). " +
                   "bubblewrap needs unprivileged user namespaces; see the public server guide.";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or OperationCanceledException or IOException)
        {
            return $"a test sandbox couldn't run: {ex.Message}";
        }
        finally
        {
            try { home.Delete(recursive: true); } catch { }
        }
    }

    private readonly Dictionary<string, int> _running = [];

    /// <summary>How many chats and sessions <paramref name="userId"/> has running.</summary>
    public int Running(string userId)
    {
        lock (_running) return _running.GetValueOrDefault(userId);
    }

    /// <summary>A place among <paramref name="userId"/>'s <see cref="SandboxOptions.MaxRunning"/>, held until disposed; null when they're all taken.</summary>
    public IDisposable? TryTakeSlot(string userId)
    {
        lock (_running)
        {
            if (_running.GetValueOrDefault(userId) >= Math.Max(1, options.Value.MaxRunning)) return null;
            return TakeSlotAnyway(userId);
        }
    }

    /// <summary>Counts a process that's already running, such as one a previous server left in a relay.</summary>
    public IDisposable TakeSlotAnyway(string userId)
    {
        lock (_running) _running[userId] = _running.GetValueOrDefault(userId) + 1;
        return new Slot(this, userId);
    }

    private sealed class Slot(Sandbox owner, string userId) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 1) return;
            lock (owner._running)
            {
                var left = owner._running.GetValueOrDefault(userId) - 1;
                if (left > 0) owner._running[userId] = left;
                else owner._running.Remove(userId);
            }
        }
    }

    /// <summary>Rewrites <paramref name="psi"/> to run in <paramref name="user"/>'s sandbox, seeing only <paramref name="environment"/>.</summary>
    public void Apply(ProcessStartInfo psi, WebUser user, IReadOnlyDictionary<string, string>? environment = null,
        IEnumerable<string>? extraBinds = null)
    {
        var wrapped = Wrap(psi.FileName, [.. psi.ArgumentList], psi.WorkingDirectory, user, environment, extraBinds);
        psi.FileName = wrapped.Command;
        psi.ArgumentList.Clear();
        foreach (var arg in wrapped.Args) psi.ArgumentList.Add(arg);
        psi.WorkingDirectory = null;
        psi.Environment.Clear();
        foreach (var (k, v) in wrapped.Environment) psi.Environment[k] = v;
    }

    /// <summary>The absolute, link-free path of <paramref name="name"/>, looked up on PATH unless it's a path.</summary>
    public static string ResolveExecutable(string name)
    {
        string? found = null;
        if (name.Contains('/')) found = Path.GetFullPath(name);
        else
        {
            foreach (var dir in (System.Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate)) { found = Path.GetFullPath(candidate); break; }
            }
        }
        if (found is null || !File.Exists(found))
            throw new Cli.FuseraftCliException($"'{name}' isn't installed or isn't on PATH, and the sandbox needs it.");
        return new FileInfo(found).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? found;
    }

    private static bool IsUnderSystemDir(string path) => SystemDirs.Any(d => IsUnder(d, path));

    internal static bool IsUnder(string root, string path)
    {
        root = root.TrimEnd('/');
        return path == root || path.StartsWith(root + "/", StringComparison.Ordinal);
    }
}
