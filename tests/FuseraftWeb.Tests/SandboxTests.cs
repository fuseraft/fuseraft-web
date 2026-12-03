using System.Diagnostics;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Sandbox;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class SandboxTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fw-sandbox-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private WebUser User(string name, bool admin = false) => new()
    {
        Id = name, UserName = name, IsAdmin = admin,
        Home = Path.Combine(_root, "homes", name),
        WorkspaceRoots = [Path.Combine(_root, "workspaces", name)],
    };

    private static Sandbox Fake(bool enabled = true, int maxRunning = 2) =>
        new(Options.Create(new SandboxOptions { Enabled = enabled, MaxRunning = maxRunning })) { Resolver = name => "/usr/bin/" + Path.GetFileName(name) };

    private static Sandbox Real() => new(Options.Create(new SandboxOptions { Enabled = true }));

    /// <summary>Whether this machine can run a real sandbox: Linux, bubblewrap, socat and user namespaces.</summary>
    private static readonly Lazy<bool> Available = new(() => Real().CheckAsync().GetAwaiter().GetResult() is null);

    [Fact]
    public void Applies_OnlyToNonAdmins_AndOnlyWhenEnabled()
    {
        if (OperatingSystem.IsWindows()) return; // Sandboxing is Linux-only.
        Assert.True(Fake().Applies(User("bob")));
        Assert.False(Fake().Applies(User("root", admin: true)));
        Assert.False(Fake(enabled: false).Applies(User("bob")));
        Assert.False(Fake().Applies(null));
    }

    [Fact]
    public void Wrap_BindsOnlyTheirHomeAndRoots_AndPassesNoServerEnvironment()
    {
        if (OperatingSystem.IsWindows()) return; // Sandboxing is Linux-only.
        var bob = User("bob");
        var wrapped = Fake().Wrap("fuseraft", ["repl", "--vscode"], bob.WorkspaceRoots[0], bob,
            new Dictionary<string, string> { ["ANTHROPIC_API_KEY"] = "sk-bob" });

        Assert.Equal("/usr/bin/bwrap", wrapped.Command);
        var args = string.Join(' ', wrapped.Args);
        Assert.Contains("--unshare-all", args);
        // It kills the sandbox when the thread that started it exits, and .NET retires idle thread-pool threads.
        Assert.DoesNotContain("--die-with-parent", args);
        Assert.Contains($"--bind {bob.Home} {bob.Home}", args);
        Assert.Contains($"--bind {bob.WorkspaceRoots[0]} {bob.WorkspaceRoots[0]}", args);
        Assert.Contains($"--ro-bind {Sandbox.EgressDirectory} {Sandbox.EgressMount}", args);
        Assert.Contains($"--chdir {bob.WorkspaceRoots[0]}", args);
        Assert.DoesNotContain(Path.Combine(_root, "homes", "alice"), args);
        Assert.Equal(["/usr/bin/fuseraft", "repl", "--vscode"], wrapped.Args.TakeLast(3));
        Assert.DoesNotContain("sk-bob", args);

        Assert.Equal("sk-bob", wrapped.Environment["ANTHROPIC_API_KEY"]);
        Assert.Equal(bob.Home, wrapped.Environment["FUSERAFT_HOME"]);
        Assert.Equal($"http://127.0.0.1:{Sandbox.ProxyPort}", wrapped.Environment["HTTPS_PROXY"]);
        Assert.Equal(
            ["ANTHROPIC_API_KEY", "FUSERAFT_HOME", "GIT_TERMINAL_PROMPT", "HOME", "HTTPS_PROXY", "HTTP_PROXY", "LANG", "NO_PROXY",
             "PATH", "TMPDIR", "http_proxy", "https_proxy", "no_proxy"],
            wrapped.Environment.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Wrap_DoesNotBindARootInsideTheirHomeTwice()
    {
        if (OperatingSystem.IsWindows()) return; // Sandboxing is Linux-only.
        var bob = User("bob");
        bob.WorkspaceRoots = [Path.Combine(bob.Home, "work")];

        var args = string.Join(' ', Fake().Wrap("fuseraft", [], null, bob).Args);

        Assert.DoesNotContain($"--bind {bob.WorkspaceRoots[0]}", args);
        Assert.Contains($"--chdir {bob.Home}", args);
    }

    [Fact]
    public void Slots_StopAtMaxRunning_AndComeBackWhenReleased()
    {
        var sandbox = Fake(maxRunning: 2);
        var first   = sandbox.TryTakeSlot("bob");
        var second  = sandbox.TryTakeSlot("bob");

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Null(sandbox.TryTakeSlot("bob"));
        Assert.NotNull(sandbox.TryTakeSlot("alice"));

        first!.Dispose();
        first.Dispose();
        Assert.Equal(1, sandbox.Running("bob"));
        Assert.NotNull(sandbox.TryTakeSlot("bob"));
    }

    [Fact]
    public async Task Check_PassesWhenOff_AndExplainsAMissingBubblewrap()
    {
        Assert.Null(await Fake(enabled: false).CheckAsync());
        if (OperatingSystem.IsWindows()) return;

        var missing = new Sandbox(Options.Create(new SandboxOptions { Enabled = true, Bwrap = "/nonexistent/bwrap" }));
        Assert.Contains("isn't installed", await missing.CheckAsync());
    }

    [Fact]
    public async Task RealSandbox_SeesOnlyItsOwnFiles_AndHasNoNetworkOrServerEnvironment()
    {
        if (!Available.Value) return;

        var bob   = User("bob");
        var alice = User("alice");
        Directory.CreateDirectory(alice.Home);
        File.WriteAllText(Path.Combine(alice.Home, "secret"), "alice's");
        Directory.CreateDirectory(bob.Home);

        var psi = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(
            $"cat {Path.Combine(alice.Home, "secret")} 2>/dev/null || echo no-alice; " +
            $"echo mine > {Path.Combine(bob.Home, "note")} && echo wrote-own; " +
            $"echo x > {Path.Combine(_root, "outside")} 2>/dev/null; " +
            "echo \"key=${FW_SANDBOX_TEST_SECRET:-none}\"; " +
            "echo \"interfaces=$(grep -c : /proc/net/dev)\"");
        psi.Environment["FW_SANDBOX_TEST_SECRET"] = "server-secret";
        Real().Apply(psi, bob);

        using var proc = Process.Start(psi)!;
        var output = await proc.StandardOutput.ReadToEndAsync();
        await proc.WaitForExitAsync();

        Assert.Contains("no-alice", output);
        Assert.Contains("wrote-own", output);
        Assert.Contains("key=none", output);
        Assert.Contains("interfaces=1", output);
        Assert.DoesNotContain("server-secret", output);
        Assert.Equal("mine\n", File.ReadAllText(Path.Combine(bob.Home, "note")));
        Assert.False(File.Exists(Path.Combine(_root, "outside")));
    }

    [Fact]
    public async Task RealSandbox_EndsWithItsCommand_EvenWithProcessesLeftRunning()
    {
        if (!Available.Value) return;

        var psi = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("sleep 300 & echo started; exit 7");
        Real().Apply(psi, User("bob"));

        using var proc = Process.Start(psi)!;
        var output = await proc.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(20));
        await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal("started\n", output);
        Assert.Equal(7, proc.ExitCode);
    }
}
