using System.Text.Json;
using fuseraft.Web.Models;
using fuseraft.Web.Services.Cli;
using Microsoft.Extensions.Options;

namespace FuseraftWeb.Tests;

public sealed class FuseraftCliTests
{
    private static JsonDocument Doc(string json) => JsonDocument.Parse(json);

    [Fact]
    public void ParseList_ReadsItems()
    {
        var items = FuseraftCli.ParseList<WireSession>(Doc(
            """{"protocolVersion":1,"items":[{"sessionId":"abcd1234","task":"t","isComplete":true,"turnCount":3,"futureField":1}]}"""));

        var s = Assert.Single(items);
        Assert.Equal("abcd1234", s.SessionId);
        Assert.True(s.IsComplete);
        Assert.Equal(3, s.TurnCount);
    }

    [Fact]
    public void ParseItem_ReadsItem()
    {
        var detail = FuseraftCli.ParseItem<WireSessionDetail>(Doc(
            """{"protocolVersion":1,"item":{"sessionId":"abcd1234","messages":[{"agentName":"Dev","content":"hi","toolCalls":[{"name":"write_file","succeeded":true}]}]}}"""));

        var msg = Assert.Single(detail.Messages);
        Assert.Equal("Dev", msg.AgentName);
        Assert.Equal("write_file", Assert.Single(msg.ToolCalls).Name);
    }

    [Fact]
    public void ErrorEnvelope_Throws()
    {
        var ex = Assert.Throws<FuseraftCliException>(() =>
            FuseraftCli.ParseList<WireSession>(Doc("""{"protocolVersion":1,"error":"Session not found: x"}""")));
        Assert.Contains("Session not found", ex.Message);
    }

    [Fact]
    public void OtherProtocolVersion_Throws()
    {
        var ex = Assert.Throws<FuseraftCliException>(() =>
            FuseraftCli.ParseList<WireSession>(Doc("""{"protocolVersion":2,"items":[]}""")));
        Assert.Contains("protocol version 2", ex.Message);
    }

    [Fact]
    public void MissingProtocolVersion_ExplainsTheUpgrade()
    {
        var ex = Assert.Throws<FuseraftCliException>(() =>
            FuseraftCli.ParseList<WireSession>(Doc("""{"items":[]}""")));
        Assert.Contains("fuseraft update", ex.Message);
    }

    [Fact]
    public void NonEnvelope_Throws()
    {
        Assert.Throws<FuseraftCliException>(() => FuseraftCli.ParseList<WireSession>(Doc("[]")));
    }

    [Fact]
    public void Unwrapped_JoinsAWrappedMessage()
    {
        Assert.Equal("File '/w/bad.yaml' is missing the top-level 'Orchestration' key.",
            FuseraftCli.Unwrapped("✗ File '/w/bad.yaml' is missing the \ntop-level 'Orchestration' key.\n"));
        Assert.Null(FuseraftCli.Unwrapped(" \n"));
    }

    // A stand-in fuseraft that exports chat "new", can't find chat "missing", and, like a fuseraft too old to
    // export, ignores the options for anything else and prints its session table.
    private static FuseraftCli ScriptedCli(string dir)
    {
        var script = Path.Combine(dir, "fuseraft");
        File.WriteAllText(script, """
            #!/bin/sh
            case "$3" in
              new) printf '# Chat\n' > "$5" ;;
              missing) echo "REPL chat not found: missing" >&2; exit 1 ;;
              *) echo "Session  Status" ;;
            esac
            """.Replace("\r\n", "\n"));
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new FuseraftCli(Options.Create(new FuseraftCliOptions { Binary = script }));
    }

    [Fact]
    public async Task ExportChat_ReadsWhatFuseraftWrote_NullFromOneTooOld_AndThrowsForAMissingChat()
    {
        if (OperatingSystem.IsWindows()) return; // runs a shell script as the fuseraft binary
        var dir = Directory.CreateTempSubdirectory("fuseraft-cli-test-").FullName;
        try
        {
            var cli = ScriptedCli(dir);

            Assert.Equal("# Chat\n", await cli.ExportChatAsync("new"));
            Assert.Null(await cli.ExportChatAsync("old"));
            var error = await Assert.ThrowsAsync<FuseraftCliException>(() => cli.ExportChatAsync("missing"));
            Assert.Contains("not found", error.Message);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ASandboxedUser_CantStartMoreThanTheirShare()
    {
        var sandbox = new fuseraft.Web.Services.Sandbox.Sandbox(Options.Create(
            new fuseraft.Web.Services.Sandbox.SandboxOptions { Enabled = true, MaxRunning = 1 }));
        if (!sandbox.Enabled) return;
        var cli  = new FuseraftCli(Options.Create(new FuseraftCliOptions()), sandbox: sandbox);
        var user = new fuseraft.Web.Services.Users.WebUser { Id = "b", UserName = "b", Home = "/nonexistent/b" };
        using var running = sandbox.TryTakeSlot("b");

        var ex = await Assert.ThrowsAsync<FuseraftCliException>(() => cli.ForUser(user).StartBridgeAsync(["repl", "--vscode"]));

        Assert.Contains("already have 1", ex.Message);
        Assert.Equal(1, sandbox.Running("b"));
    }

    [Fact]
    public async Task An_isolated_command_sees_none_of_the_servers_environment_and_its_home_as_HOME()
    {
        if (OperatingSystem.IsWindows()) return;
        const string secret = "FUSERAFT_WEB_TEST_SERVER_SECRET";
        Environment.SetEnvironmentVariable(secret, "server-only");
        var home = Directory.CreateTempSubdirectory("fuseraft-web-isolated").FullName;
        try
        {
            var shell = new FuseraftCli(Options.Create(new FuseraftCliOptions { Binary = "/bin/sh" }));
            var crew  = shell.ForHome(home).WithEnvironment(new Dictionary<string, string> { ["CREW_KEY"] = "k" }, isolated: true);
            var open  = shell.ForHome(home).WithEnvironment(new Dictionary<string, string> { ["CREW_KEY"] = "k" });

            var seen = await crew.RunInAsync(home, "-c", "env >&2");

            Assert.Contains("CREW_KEY=k", seen);
            Assert.Contains($"HOME={home}", seen);
            Assert.Contains($"FUSERAFT_HOME={home}", seen);
            Assert.Contains(seen, l => l.StartsWith("PATH="));
            Assert.DoesNotContain(seen, l => l.StartsWith(secret));
            Assert.Contains($"{secret}=server-only", await open.RunInAsync(home, "-c", "env >&2"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(secret, null);
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public async Task Cancelling_a_command_kills_it()
    {
        if (OperatingSystem.IsWindows()) return;
        var shell = new FuseraftCli(Options.Create(new FuseraftCliOptions { Binary = "/bin/sh" }));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var started = DateTime.UtcNow;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => shell.RunInAsync(Path.GetTempPath(), cts.Token, "-c", "sleep 30"));

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
    }
}
