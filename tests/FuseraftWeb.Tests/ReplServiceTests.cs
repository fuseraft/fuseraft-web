using fuseraft.Web.Services.Audit;
using fuseraft.Web.Models;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class ReplServiceTests : IDisposable
{
    private readonly FakeCli    _cli      = new();
    private readonly HitlBroker _broker   = new();
    private readonly Accounts   _accounts = new();
    private readonly ModelProfileRegistry _profiles = new() { UseKeychain = false };

    public void Dispose() => _accounts.Dispose();

    private static object Ready() => new { type = "ready", protocolVersion = 1, sessionId = "r1", model = "grok-4.7" };

    [Fact]
    public async Task Chat_UsesTheProfilesConnection_AndItsKeyGoesToTheProcessOnly()
    {
        var bob = _accounts.Add("bob", roots: ["/w"]);
        await _profiles.For(bob).SaveAsync(new ModelProfile
        {
            Id = "p1", Name = "Local", ModelId = "llama3.1:8b", Provider = "ollama", Endpoint = "http://gpu-box:11434",
        }, "sk-bob", AuditActor.System);
        _cli.Bridges.Enqueue(new FakeBridge().Send(Ready()));
        var repl = new ReplService(_profiles, _cli, _broker);

        var key = await repl.CreateSessionAsync(bob, "p1", "", "/w");

        Assert.Equal(["repl", "--vscode", "--no-banner", "--model", "llama3.1:8b",
                      "--provider", "ollama", "--endpoint", "http://gpu-box:11434"], _cli.Started[0].Args);
        Assert.Empty(_cli.Runs); // nothing written to the account's config
        Assert.Equal("sk-bob", _cli.Environments[0]!["FUSERAFT_API_KEY"]);
        Assert.Equal([bob.Home], _cli.Homes.Distinct());
        Assert.NotNull(repl.GetSession(bob, key));
    }

    [Fact]
    public async Task A_bot_chat_runs_as_the_bot_in_its_own_session()
    {
        var bob = _accounts.Add("bob", roots: ["/w"]);
        await _profiles.For(bob).SaveAsync(new ModelProfile { Id = "p1", Name = "Grok", ModelId = "grok-4.7" }, "sk-bob", AuditActor.System);
        _cli.Bridges.Enqueue(new FakeBridge().Send(Ready()));
        var repl = new ReplService(_profiles, _cli, _broker);

        var key = await repl.StartBotChatAsync(bob, "/w", new WireBot { Name = "medic", SessionId = "s9" });

        Assert.Equal(["repl", "--vscode", "--no-banner", "--bot", "medic", "--model", "grok-4.7", "--resume", "s9"], _cli.Started[0].Args);
        Assert.Equal(Path.GetFullPath("/w"), _cli.Started[0].Cwd);
        Assert.Equal(Path.GetFullPath("/w"), _cli.Environments[0]!["FUSERAFT_BOT_ROOT"]);
        Assert.Equal("medic", _cli.Tags[0]!.Extra["bot"]);
        Assert.Equal("medic", repl.GetSession(bob, key)!.Bot);
    }

    [Fact]
    public async Task A_bot_on_a_model_with_no_profile_says_so()
    {
        var bob = _accounts.Add("bob", roots: ["/w"]);
        await _profiles.For(bob).SaveAsync(new ModelProfile { Id = "p1", Name = "Grok", ModelId = "grok-4.7" }, "sk-bob", AuditActor.System);
        var repl = new ReplService(_profiles, _cli, _broker);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repl.StartBotChatAsync(bob, "/w", new WireBot { Name = "medic", Model = "claude-sonnet-5-5" }));
        Assert.Contains("Add a model profile", ex.Message);
        Assert.Empty(_cli.Started);
    }

    [Fact]
    public async Task A_keyless_profile_for_a_local_server_gets_fuserafts_placeholder_key()
    {
        var bob = _accounts.Add("bob", roots: ["/w"]);
        await _profiles.For(bob).SaveAsync(new ModelProfile
        {
            Id = "p1", Name = "Local", ModelId = "qwen3", Provider = "other", Endpoint = "http://127.0.0.1:8000/v1",
        }, null, AuditActor.System);
        _cli.Bridges.Enqueue(new FakeBridge().Send(Ready()));
        var repl = new ReplService(_profiles, _cli, _broker);

        await repl.CreateSessionAsync(bob, "p1", "", "/w");

        Assert.Equal("no-key", _cli.Environments[0]!["FUSERAFT_API_KEY"]);
    }

    [Fact]
    public async Task A_keyless_profile_for_a_public_endpoint_gets_no_key()
    {
        var bob = _accounts.Add("bob", roots: ["/w"]);
        await _profiles.For(bob).SaveAsync(new ModelProfile { Id = "p1", Name = "Grok", ModelId = "grok-4.7", Provider = "xai" }, null, AuditActor.System);
        _cli.Bridges.Enqueue(new FakeBridge().Send(Ready()));
        var repl = new ReplService(_profiles, _cli, _broker);

        await repl.CreateSessionAsync(bob, "p1", "", "/w");

        Assert.False(_cli.Environments[0]!.ContainsKey("FUSERAFT_API_KEY"));
    }

    [Fact]
    public async Task A_chat_whose_fuseraft_exits_ends_keeps_its_reason_and_takes_no_more_messages()
    {
        var bob = _accounts.Add("bob", roots: ["/w"]);
        await _profiles.For(bob).SaveAsync(new ModelProfile { Id = "p1", Name = "Grok", ModelId = "grok-4.7" }, "sk-bob", AuditActor.System);
        var bridge = new FakeBridge().Send(new { type = "error", text = "fuseraft is not configured. No API key." });
        _cli.Bridges.Enqueue(bridge);
        var repl = new ReplService(_profiles, _cli, _broker);
        var key = await repl.CreateSessionAsync(bob, "p1", "", "/w");

        bridge.Exit(1);
        var session = repl.GetSession(bob, key)!;
        await Wait.UntilAsync(() => session.Ended, "the chat to end");
        repl.SendMessage(bob, key, "look around");

        Assert.Equal(ReplStatus.Error, session.Status);
        Assert.Equal("fuseraft is not configured. No API key.", session.Error);
        Assert.DoesNotContain(session.Messages, m => m.Role == "user");
        Assert.Empty(bridge.InputLines);
    }

    [Theory]
    [InlineData("", "", new string[0])]
    [InlineData("other", "https://gw.example/v1", new[] { "--endpoint", "https://gw.example/v1" })]
    [InlineData("anthropic", "", new[] { "--provider", "anthropic" })]
    public void ConnectionArgs_PassOnlyWhatTheProfileSets(string provider, string endpoint, string[] expected)
    {
        var profile = new ModelProfile { Id = "p", ModelId = "m", Provider = provider, Endpoint = endpoint };
        Assert.Equal(expected, ReplService.ConnectionArgs(profile));
    }

    [Fact]
    public async Task Chats_AreTheirOwnersOnly_EvenForAdmins()
    {
        var bob = _accounts.Add("bob", roots: ["/w"]);
        await _profiles.For(bob).SaveAsync(new ModelProfile { Id = "p1", Name = "Grok", ModelId = "grok-4.7" }, "sk-bob", AuditActor.System);
        var bridge = new FakeBridge().Send(Ready());
        _cli.Bridges.Enqueue(bridge);
        var repl = new ReplService(_profiles, _cli, _broker);
        var key  = await repl.CreateSessionAsync(bob, "p1", "", "/w");
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.SessionId == "r1", "the chat to be ready");

        Assert.Null(repl.GetSession(_accounts.Alice, key));
        Assert.Empty(repl.GetSessions(_accounts.Alice));
        repl.SendMessage(_accounts.Alice, key, "hijack");
        repl.CloseSession(_accounts.Alice, key);

        Assert.DoesNotContain(bridge.InputLines, l => l.Contains("hijack"));
        Assert.NotNull(repl.GetSession(bob, key));
    }

    [Fact]
    public async Task SwitchingSessions_FollowsTheNewSessionId()
    {
        var bob = _accounts.Add("bob", roots: ["/w"]);
        await _profiles.For(bob).SaveAsync(new ModelProfile { Id = "p1", Name = "Grok", ModelId = "grok-4.7" }, "sk-bob", AuditActor.System);
        var bridge = new FakeBridge()
            .Send(Ready())
            .Send(new { type = "title", sessionId = "r2", title = "other chat", autoTitle = false })
            .Send(new { type = "approval_request", kind = "shell_command", command = "ls" });
        _cli.Bridges.Enqueue(bridge);
        var repl = new ReplService(_profiles, _cli, _broker);

        var key = await repl.CreateSessionAsync(bob, "p1", "", "/w");

        await Wait.UntilAsync(() => _broker.GetPending(bob).Count == 1, "the approval");
        Assert.Equal("r2", repl.GetSession(bob, key)!.SessionId);
        Assert.Equal("r2", _broker.GetPending(bob).Single().SessionId);
    }

    [Fact]
    public async Task AnsweredApproval_LeavesANoteInTheChat()
    {
        var (repl, bob, key, bridge) = await ReplyInProgressAsync();
        bridge.Send(new { type = "approval_request", kind = "shell_command", command = "npm test" });
        await Wait.UntilAsync(() => _broker.GetPending(bob).Count == 1, "the approval");

        _broker.Respond(bob, AuditActor.System, _broker.GetPending(bob).Single().Id, true);

        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Messages.Any(m => m.Role == "system"), "the note");
        Assert.Equal("✓ Approved `npm test`", repl.GetSession(bob, key)!.Messages[^1].Text);
    }

    [Theory]
    [InlineData("file_write", false, "✕ Denied patch_file `/w/a.txt`")]
    [InlineData("tool_action", true, "✓ Approved `Http.get`")]
    [InlineData("route_approval", false, "✕ Denied the handoff from Planner to Developer")]
    public void ApprovalNote_NamesWhatWasAsked(string kind, bool approved, string expected)
    {
        var request = new PendingApproval
        {
            SessionId = "r1", Kind = kind, Action = kind == "file_write" ? "patch_file" : "get",
            Path = "/w/a.txt", Plugin = "Http", SourceAgent = "Planner", TargetAgent = "Developer",
        };
        Assert.Equal(expected, ReplService.ApprovalNote(request, approved));
    }

    [Fact]
    public void ApprovalNote_SaysWhatANeverAnswerCovers()
    {
        var request = new PendingApproval { SessionId = "r1", Kind = "shell_command", Command = "git push", NeverLabel = "commands using git" };
        request.SetAnswer(false, "never");

        Assert.Equal("✕ Denied `git push`, and never: commands using git", ReplService.ApprovalNote(request, false));
    }

    [Fact]
    public void ApprovalNote_KeepsACommandToOneShortLine()
    {
        var request = new PendingApproval { SessionId = "r1", Kind = "shell_command", Command = "echo `a`\n" + new string('x', 200) };

        var note = ReplService.ApprovalNote(request, true);

        Assert.StartsWith("✓ Approved `echo 'a' xxx", note);
        Assert.EndsWith("…`", note);
    }

    private async Task<(ReplService Repl, WebUser Bob, string Key, FakeBridge Bridge)> ReplyInProgressAsync()
    {
        var bob = _accounts.Add("bob", roots: ["/w"]);
        await _profiles.For(bob).SaveAsync(new ModelProfile { Id = "p1", Name = "Grok", ModelId = "grok-4.7" }, "sk-bob", AuditActor.System);
        var bridge = new FakeBridge().Send(Ready());
        _cli.Bridges.Enqueue(bridge);
        var repl = new ReplService(_profiles, _cli, _broker);
        var key  = await repl.CreateSessionAsync(bob, "p1", "", "/w");
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.SessionId == "r1", "the chat to be ready");
        repl.SendMessage(bob, key, "refactor the parser");
        bridge.Send(new { type = "token", text = "Reading the parser" });
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.StreamingText == "Reading the parser", "the reply to stream");
        return (repl, bob, key, bridge);
    }

    [Fact]
    public async Task Cleared_EmptiesTheChat_AndFollowsTheNewSession()
    {
        var (repl, bob, key, bridge) = await ReplyInProgressAsync();
        bridge.Send(new { type = "message_end", turnIndex = 1, toolCalls = Array.Empty<string>() });
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Status == ReplStatus.Idle, "the reply to end");

        repl.SendMessage(bob, key, "/clear");
        bridge.Send(new { type = "text", text = "Started a new chat." })
              .Send(new { type = "cleared", sessionId = "r9", previousSessionId = "r1" })
              .Send(new { type = "title", sessionId = "r9", title = (string?)null, autoTitle = (string?)null })
              .Send(new { type = "message_end", turnIndex = 0, toolCalls = Array.Empty<string>() });

        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Status == ReplStatus.Idle, "the command to end");
        var chat = repl.GetSession(bob, key)!;
        Assert.Equal("r9", chat.SessionId);
        Assert.Empty(chat.Messages);
    }

    [Fact]
    public async Task Todo_ReplacesTheList_AndClearEmptiesIt()
    {
        var (repl, bob, key, bridge) = await ReplyInProgressAsync();
        bridge.Send(new { type = "todo", items = new[] { new { content = "Boil water", status = "completed" }, new { content = "Steep tea", status = "in_progress" } } })
              .Send(new { type = "todo", items = new[] { new { content = "Boil water", status = "completed" }, new { content = "Steep tea", status = "completed" }, new { content = "Serve", status = "pending" } } });
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Todo.Count == 3, "the second list");

        var chat = repl.GetSession(bob, key)!;
        Assert.Equal(["completed", "completed", "pending"], chat.Todo.Select(t => t.Status));
        Assert.Equal("Serve", chat.Todo[2].Content);

        bridge.Send(new { type = "message_end", turnIndex = 1, toolCalls = Array.Empty<string>() });
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Status == ReplStatus.Idle, "the reply to end");
        repl.SendMessage(bob, key, "/clear");
        bridge.Send(new { type = "cleared", sessionId = "r9", previousSessionId = "r1" })
              .Send(new { type = "message_end", turnIndex = 0, toolCalls = Array.Empty<string>() });
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Todo.Count == 0, "the list to go with the old chat");

        Assert.Equal("r9", repl.GetSession(bob, key)!.SessionId);
    }

    private static object Tools(bool matchesDefaults = true, bool shellOn = true) => new
    {
        type = "tools", safeMode = false, active = 3, matchesDefaults,
        categories = new object[]
        {
            new { name = "Shell", description = "Run commands", optional = false, enabled = shellOn, blocked = (string?)null,
                  tools = new[] { new { name = "shell_run", description = "Run", enabled = true, blocked = (string?)null } } },
            new { name = "Git", description = "Git", optional = false, enabled = true, blocked = (string?)null,
                  tools = new[] { new { name = "git_commit", description = "Commit", enabled = true, blocked = (string?)null } } },
        },
    };

    [Fact]
    public async Task ToolsChange_GoesQuietly_AndItsEndIsntAReply()
    {
        var bob = _accounts.Add("bob", roots: ["/w"]);
        await _profiles.For(bob).SaveAsync(new ModelProfile { Id = "p1", Name = "Grok", ModelId = "grok-4.7" }, "sk-bob", AuditActor.System);
        var bridge = new FakeBridge().Send(Ready()).Send(Tools());
        _cli.Bridges.Enqueue(bridge);
        var repl = new ReplService(_profiles, _cli, _broker);
        var key  = await repl.CreateSessionAsync(bob, "p1", "", "/w");
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Tools is not null, "the tools");

        Assert.True(repl.ChangeTools(bob, key, "disable", "Shell"));
        Assert.True(repl.GetSession(bob, key)!.ToolsChanging);
        // Sent right behind it, before the command's message_end comes back.
        repl.SendMessage(bob, key, "what changed?");
        bridge.Send(Tools(matchesDefaults: false, shellOn: false))
              .Send(new { type = "message_end", turnIndex = 0, toolCalls = Array.Empty<string>() });

        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Tools!.MatchesDefaults == false, "the new tools");
        await Wait.UntilAsync(() => !repl.GetSession(bob, key)!.ToolsChanging, "the command to end");
        var chat = repl.GetSession(bob, key)!;
        Assert.False(chat.Tools!.Categories[0].Enabled);
        Assert.Equal(ReplStatus.Thinking, chat.Status); // still waiting on the reply to "what changed?"
        Assert.Equal(["what changed?"], chat.Messages.Select(m => m.Text));
        Assert.Contains("""{"type":"user_input","text":"/tools disable Shell","quiet":true}""", bridge.InputLines);
    }

    [Fact]
    public async Task ToolsChange_OnlyNamesTheChatHas_AndNotMidReply()
    {
        var (repl, bob, key, bridge) = await ReplyInProgressAsync();
        bridge.Send(Tools());
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Tools is not null, "the tools");

        Assert.False(repl.ChangeTools(bob, key, "disable", "Shell")); // the reply is still streaming

        bridge.Send(new { type = "message_end", turnIndex = 1, toolCalls = Array.Empty<string>() });
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Status == ReplStatus.Idle, "the reply to end");
        Assert.False(repl.ChangeTools(bob, key, "disable", "Shell\n/exit"));
        Assert.False(repl.ChangeTools(bob, key, "restrict", "Shell"));
        Assert.False(repl.ChangeTools(bob, key, "save", "Shell"));
        Assert.False(repl.ChangeTools(_accounts.Alice, key, "save"));
        Assert.True(repl.ChangeTools(bob, key, "enable", "git_commit"));
        Assert.True(repl.ChangeTools(bob, key, "save"));
        Assert.Equal(2, bridge.InputLines.Count(l => l.Contains("\"quiet\":true")));
    }

    [Fact]
    public async Task MidReply_MessageGoesToTheCli_BelowWhatStreamedSoFar()
    {
        var (repl, bob, key, bridge) = await ReplyInProgressAsync();

        repl.SendMessage(bob, key, "keep the public API");

        Assert.Contains(bridge.InputLines, l => l.Contains("keep the public API"));
        var chat = repl.GetSession(bob, key)!;
        Assert.Equal(["user", "assistant", "user"], chat.Messages.Select(m => m.Role));
        Assert.Equal("Reading the parser", chat.Messages[1].Text);
        Assert.Equal(ReplStatus.Thinking, chat.Status);
        Assert.Equal("1", _cli.Tags.Single()!.Extra["inputWhileBusy"]);
    }

    [Fact]
    public async Task MidReply_OlderCli_KeepsTheInputForAfterTheReply()
    {
        _cli.Version = new Version(1, 19, 0);
        var (repl, bob, key, bridge) = await ReplyInProgressAsync();

        repl.SendMessage(bob, key, "keep the public API");

        Assert.DoesNotContain(bridge.InputLines, l => l.Contains("keep the public API"));
        Assert.False(repl.GetSession(bob, key)!.InputWhileBusy);
        Assert.False(_cli.Tags.Single()!.Extra.ContainsKey("inputWhileBusy"));
    }

    [Theory]
    [InlineData("applied", null, "HITL off")]
    [InlineData("interjection", "carried", "starts the next turn")]
    [InlineData("interjection", "dropped", "was dropped")]
    public async Task MidReply_WhatTheCliDidWithIt_IsShown(string type, string? status, string expected)
    {
        var (repl, bob, key, bridge) = await ReplyInProgressAsync();

        bridge.Send(new { type, status, count = 1, command = "/hitl off", message = "HITL off" });

        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Messages.Any(m => m.Role == "system"), "the note");
        Assert.Contains(expected, repl.GetSession(bob, key)!.Messages.Single(m => m.Role == "system").Text);
    }

    [Fact]
    public void OpenChat_IsAdopted_WithWhetherItTakesInputWhileBusy()
    {
        var bob = _accounts.Add("bob", roots: ["/w"]);
        var repl = new ReplService(_profiles, _cli, _broker);
        fuseraft.Web.Services.Relay.BridgeTag Tag(string key, bool busyInput)
        {
            var tag = new fuseraft.Web.Services.Relay.BridgeTag { Kind = ReplService.Kind, OwnerId = bob.Id, Extra = { ["key"] = key } };
            if (busyInput) tag.Extra["inputWhileBusy"] = "1";
            return tag;
        }

        repl.AdoptRunning(Tag("new", true), new FakeBridge(), bob);
        repl.AdoptRunning(Tag("old", false), new FakeBridge(), bob);

        Assert.True(repl.GetSession(bob, "new")!.InputWhileBusy);
        Assert.False(repl.GetSession(bob, "old")!.InputWhileBusy);
    }

    [Theory]
    [InlineData("fuseraft 1.20.0+253d8ef1cfbc", "1.20.0")]
    [InlineData("fuseraft 1.20.1-alpha.0.2+abc", "1.20.1")]
    [InlineData("command not found", null)]
    public void ParseVersion_ReadsTheRelease(string text, string? expected) =>
        Assert.Equal(expected is null ? null : Version.Parse(expected), fuseraft.Web.Services.Cli.FuseraftCli.ParseVersion(text));

    private static object Question(bool allowOther = true) =>
        new { type = "question", question = "Which database?", options = new[] { "Postgres", "SQLite" }, allowOther };

    private async Task<(ReplService Repl, WebUser Bob, string Key, FakeBridge Bridge)> AskedAsync(bool allowOther = true)
    {
        var (repl, bob, key, bridge) = await ReplyInProgressAsync();
        bridge.Send(Question(allowOther));
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Question is not null, "the question");
        return (repl, bob, key, bridge);
    }

    [Fact]
    public async Task Chats_OptInToQuestions()
    {
        var (_, _, _, _) = await ReplyInProgressAsync();
        Assert.Equal("1", _cli.Environments[0]!["FUSERAFT_VSCODE_QUESTIONS"]);
    }

    [Fact]
    public async Task Question_IsAnswered_WithAnOptionOrOwnText()
    {
        var (repl, bob, key, bridge) = await AskedAsync();
        var q = repl.GetSession(bob, key)!.Question!;
        Assert.Equal(["Postgres", "SQLite"], q.Options);
        Assert.True(q.AllowOther);

        repl.AnswerQuestion(_accounts.Alice, key, "MySQL"); // not her chat
        repl.AnswerQuestion(bob, key, " DuckDB ");

        Assert.Equal(["""{"type":"question_response","answer":"DuckDB"}"""],
            bridge.InputLines.Where(l => l.Contains("question_response")));
        var chat = repl.GetSession(bob, key)!;
        Assert.Null(chat.Question);
        Assert.Contains("DuckDB", chat.Messages[^1].Text);
    }

    [Fact]
    public async Task Question_WithoutOther_OnlyTakesAnOption()
    {
        var (repl, bob, key, bridge) = await AskedAsync(allowOther: false);

        repl.AnswerQuestion(bob, key, "DuckDB");
        Assert.NotNull(repl.GetSession(bob, key)!.Question);

        repl.AnswerQuestion(bob, key, "SQLite");
        Assert.Contains(bridge.InputLines, l => l.Contains("question_response") && l.Contains("SQLite"));
    }

    [Fact]
    public async Task Question_Skipped_SendsNull()
    {
        var (repl, bob, key, bridge) = await AskedAsync();

        repl.AnswerQuestion(bob, key, null);

        Assert.Contains("""{"type":"question_response","answer":null}""", bridge.InputLines);
        Assert.StartsWith("Skipped", repl.GetSession(bob, key)!.Messages[^1].Text);
    }

    [Fact]
    public async Task Stop_SkipsTheQuestion_BeforeInterrupting()
    {
        var (repl, bob, key, bridge) = await AskedAsync();

        repl.CancelSession(bob, key);

        await Wait.UntilAsync(() => bridge.InputLines.Any(l => l.Contains("interrupt")), "the interrupt");
        var lines = bridge.InputLines.ToList();
        var skipped = lines.FindIndex(l => l.Contains("question_response"));
        Assert.InRange(skipped, 0, lines.FindIndex(l => l.Contains("interrupt")) - 1);
        Assert.Null(repl.GetSession(bob, key)!.Question);
    }

    [Fact]
    public async Task OpenChat_IsAdopted_WithItsOpenQuestion()
    {
        var bob = _accounts.Add("bob", roots: ["/w"]);
        var repl = new ReplService(_profiles, _cli, _broker);
        var tag = new fuseraft.Web.Services.Relay.BridgeTag { Kind = ReplService.Kind, OwnerId = bob.Id, Extra = { ["key"] = "k1" } };

        repl.AdoptRunning(tag, new FakeBridge().Send(Ready()).Send(Question()), bob);

        await Wait.UntilAsync(() => repl.GetSession(bob, "k1")!.Question is not null, "the open question");
    }

    [Fact]
    public async Task NonAdmin_CantChatOutsideTheirWorkspaces()
    {
        var bob = _accounts.Add("bob", roots: ["/w"]);
        var repl = new ReplService(_profiles, _cli, _broker);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repl.CreateSessionAsync(bob, "p1", "", "/etc"));
        Assert.Empty(_cli.Started);
    }

    [Fact]
    public async Task OpenChat_IsAdopted_WithWhatWasTyped()
    {
        var bob = _accounts.Add("bob", roots: ["/w"]);
        var repl = new ReplService(_profiles, _cli, _broker);
        var bridge = new FakeBridge()
            .Send(Ready())
            .Send(new { type = "replayed_input", text = "what is 2+2?", raw = false })
            .Send(new { type = "token", text = "4" })
            .Send(new { type = "message_end" })
            .Send(new { type = "replayed_input", text = "now write it to a file", raw = false })
            .Send(new { type = "approval_request", kind = "file_write", path = "/w/a.txt" });
        var tag = new fuseraft.Web.Services.Relay.BridgeTag
        {
            Kind = ReplService.Kind, OwnerId = bob.Id,
            Extra = { ["key"] = "k1", ["profileId"] = "p1", ["modelId"] = "grok-4.7", ["cwd"] = "/w" },
        };

        repl.AdoptRunning(tag, bridge, bob);

        await Wait.UntilAsync(() => _broker.GetPending(bob).Count == 1, "the open approval");
        var chat = repl.GetSession(bob, "k1")!;
        Assert.Equal(["user", "assistant", "user"], chat.Messages.Select(m => m.Role));
        Assert.Equal("now write it to a file", chat.Messages[^1].Text);
        Assert.Equal(ReplStatus.Thinking, chat.Status);
        Assert.Equal("/w", chat.Cwd);
    }

    [Fact]
    public async Task StoppingTheServer_LeavesChatsOpen()
    {
        var bob = _accounts.Add("bob", roots: ["/w"]);
        await _profiles.For(bob).SaveAsync(new ModelProfile { Id = "p1", Name = "Grok", ModelId = "grok-4.7" }, "sk-bob", AuditActor.System);
        var bridge = new FakeBridge().Send(Ready());
        _cli.Bridges.Enqueue(bridge);
        var repl = new ReplService(_profiles, _cli, _broker);
        var key = await repl.CreateSessionAsync(bob, "p1", "", "/w");
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.SessionId == "r1", "the chat to be ready");

        repl.Dispose();

        Assert.False(bridge.Killed);
        var tag = _cli.Tags.Single()!;
        Assert.Equal(ReplService.Kind, tag.Kind);
        Assert.Equal(key, tag.Extra["key"]);
        Assert.Equal("p1", tag.Extra["profileId"]);
    }

    private async Task<(ReplService Repl, WebUser Bob, string Key, FakeBridge Bridge)> ReadyChatAsync(object? ready = null)
    {
        var bob = _accounts.Add("bob", roots: ["/w"]);
        await _profiles.For(bob).SaveAsync(new ModelProfile { Id = "p1", Name = "Grok", ModelId = "grok-4.7" }, "sk-bob", AuditActor.System);
        var bridge = new FakeBridge().Send(ready ?? Ready());
        _cli.Bridges.Enqueue(bridge);
        var repl = new ReplService(_profiles, _cli, _broker);
        var key  = await repl.CreateSessionAsync(bob, "p1", "", "/w");
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.SessionId == "r1", "the chat to be ready");
        return (repl, bob, key, bridge);
    }

    private static object End(long input = 0) =>
        new { type = "message_end", turnIndex = 1, toolCalls = Array.Empty<string>(), inputTokens = input, outputTokens = 7, cachedInputTokens = 0 };

    [Fact]
    public async Task Reply_KeepsItsTextAndToolCallsInOrder_WithResultsAndUsage()
    {
        var (repl, bob, key, bridge) = await ReadyChatAsync();
        repl.SendMessage(bob, key, "read it");

        bridge.Send(new { type = "token", text = "Let me " }).Send(new { type = "token", text = "look." })
              .Send(new { type = "tool_call", id = "c1", name = "read_file", summary = "README.md", args = new { path = "README.md" } })
              .Send(new { type = "tool_result", id = "c1", name = "read_file", ok = true, output = "# Demo" })
              .Send(new { type = "token", text = "It's a demo." })
              .Send(End(input: 1200));
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Status == ReplStatus.Idle, "the reply to end");

        var reply = repl.GetSession(bob, key)!.Messages[^1];
        Assert.Equal("Let me look.It's a demo.", reply.Text);
        Assert.Equal(["Let me look.", "read_file", "It's a demo."], reply.Parts.Select(p => p switch
        {
            ReplTextPart t => t.Text, ReplToolPart t => t.Name, _ => "?",
        }));
        var tool = reply.Parts.OfType<ReplToolPart>().Single();
        Assert.True(tool.Ok);
        Assert.Equal("# Demo", tool.Output);
        Assert.NotNull(tool.Elapsed);
        Assert.Contains("\"path\": \"README.md\"", tool.Args);
        Assert.Equal(1200, reply.Usage!.Input);
    }

    [Fact]
    public async Task Thinking_StreamsIntoOneReasoningPart_BeforeTheText()
    {
        var (repl, bob, key, bridge) = await ReadyChatAsync();
        repl.SendMessage(bob, key, "why?");

        bridge.Send(new { type = "thinking", text = "Weighing " }).Send(new { type = "thinking", text = "options." })
              .Send(new { type = "token", text = "Because." }).Send(End());
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Status == ReplStatus.Idle, "the reply to end");

        var parts = repl.GetSession(bob, key)!.Messages[^1].Parts;
        Assert.Equal("Weighing options.", Assert.IsType<ReplThinkingPart>(parts[0]).Text);
        Assert.Equal("Because.", Assert.IsType<ReplTextPart>(parts[1]).Text);
    }

    [Fact]
    public async Task FileChanges_AddUpPerFile_InTheReplyAndTheChat()
    {
        var (repl, bob, key, bridge) = await ReadyChatAsync();
        repl.SendMessage(bob, key, "edit");

        bridge.Send(new { type = "file_changed", path = "a.txt", sigil = "A", added = 2, removed = 0 })
              .Send(new { type = "file_changed", path = "a.txt", sigil = "M", added = 1, removed = 1 })
              .Send(new { type = "file_changes", changes = new[] { new { sigil = "A", path = "a.txt" }, new { sigil = "D", path = "old.txt" } } })
              .Send(new { type = "token", text = "Done." })
              .Send(End());
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Status == ReplStatus.Idle, "the reply to end");

        var chat = repl.GetSession(bob, key)!;
        Assert.Equal([new ReplFileChange("a.txt", "A", 3, 1), new ReplFileChange("old.txt", "D", 0, 0)], chat.Messages[^1].Changes);
        Assert.Equal(chat.Messages[^1].Changes, chat.ChangedFiles);
    }

    [Fact]
    public async Task Ready_ListsTheCommands_AndStatusFillsTheStatusLine()
    {
        var ready = new
        {
            type = "ready", protocolVersion = 1, sessionId = "r1", model = "grok-4.7",
            commands = new[] { new { usage = "/help", description = "Show this help" }, new { usage = "/model <id> [effort]", description = "Switch model" } },
        };
        var (repl, bob, key, bridge) = await ReadyChatAsync(ready);

        bridge.Send(new { type = "status", model = "grok-5", turn = 3, context = 0.42, level = "near", modes = new[] { "hitl" }, input = 9000, output = 500, cached = 8000 });
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.StatusLine is not null, "the status line");

        var chat = repl.GetSession(bob, key)!;
        Assert.Equal(["/help", "/model <id> [effort]"], chat.Commands.Select(c => c.Usage));
        var status = chat.StatusLine!;
        Assert.Equal((0.42, "near", 9000L, 500L, 8000L), (status.Context, status.Level, status.Input, status.Output, status.Cached));
        Assert.Equal(["hitl"], status.Modes);
        Assert.Equal("grok-5", chat.ModelId);
    }

    [Fact]
    public async Task Replay_ShowsTheResumedChatsEarlierTurns()
    {
        var (repl, bob, key, bridge) = await ReadyChatAsync();

        bridge.Send(new
        {
            type = "replay", total = 5, compacted = false,
            turns = new[] { new { user = "fix it", assistant = "Fixed.", toolCalls = new[] { new { name = "patch_file" } } } },
        });
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Messages.Count == 3, "the replayed turn");

        var messages = repl.GetSession(bob, key)!.Messages;
        Assert.All(messages, m => Assert.True(m.Replayed));
        Assert.Contains("last 1 of this chat's 5", messages[0].Text);
        Assert.Equal(("fix it", "Fixed."), (messages[1].Text, messages[2].Text));
        Assert.Equal(["patch_file"], messages[2].ToolCalls);
    }

    [Fact]
    public async Task ShellCommand_ShowsItsRun_AndEndsWithoutAMessageEnd()
    {
        var (repl, bob, key, bridge) = await ReadyChatAsync();

        repl.SendMessage(bob, key, "!git status");
        bridge.Send(new { type = "shell_start", command = "git status" })
              .Send(new { type = "shell_output", text = "clean" })
              .Send(new { type = "shell_end" });
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Status == ReplStatus.Idle, "the shell run to end");

        var run = Assert.Single(repl.GetSession(bob, key)!.Messages);
        Assert.Equal("shell", run.Role);
        var part = Assert.IsType<ReplShellPart>(Assert.Single(run.Parts));
        Assert.Equal(("clean\n", true), (part.Output, part.Done));
    }

    [Fact]
    public async Task MessageSentMidReply_IsQueued_UntilTheReplyTakesItIn()
    {
        var (repl, bob, key, bridge) = await ReplyInProgressAsync();

        repl.SendMessage(bob, key, "also check the tests");
        var sent = repl.GetSession(bob, key)!.Messages[^1];
        Assert.True(sent.Queued);

        bridge.Send(new { type = "interjection", status = "joined", count = 1 });
        await Wait.UntilAsync(() => !sent.Queued, "the message to be taken in");
    }

    [Fact]
    public async Task Images_GoToTheProcess_AndTheirNamesStayInTheChat()
    {
        var (repl, bob, key, bridge) = await ReadyChatAsync();

        repl.SendMessage(bob, key, "what's this?", [new ReplImage("shot.png", "data:image/png;base64,AAAA")]);

        Assert.Equal(["shot.png"], repl.GetSession(bob, key)!.Messages[^1].Images);
        var line = bridge.InputLines[^1];
        Assert.Contains("\"images\":[{\"name\":\"shot.png\",\"data\":\"data:image/png;base64,AAAA\"}]", line);
    }

    [Fact]
    public async Task Cancel_EndsToolCallsStillRunning()
    {
        var (repl, bob, key, bridge) = await ReadyChatAsync();
        repl.SendMessage(bob, key, "run the tests");

        bridge.Send(new { type = "tool_call", id = "c1", name = "shell_run", summary = "dotnet test" }).Send(new { type = "cancelled" });
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Status == ReplStatus.Idle, "the cancel");

        var tool = repl.GetSession(bob, key)!.Messages[^1].Parts.OfType<ReplToolPart>().Single();
        Assert.False(tool.Ok);
        Assert.Equal("(stopped)", tool.Output);
    }

    [Fact]
    public async Task Export_WithoutFuseraftsTranscript_WritesWhatThePageShows()
    {
        var (repl, bob, key, bridge) = await ReadyChatAsync();
        repl.SendMessage(bob, key, "read it");
        bridge.Send(new { type = "tool_call", id = "c1", name = "read_file", summary = "README.md" })
              .Send(new { type = "tool_result", id = "c1", name = "read_file", ok = true, output = "x" })
              .Send(new { type = "token", text = "It's a demo." })
              .Send(End());
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Status == ReplStatus.Idle, "the reply to end");

        var md = (await repl.ExportAsync(bob, key))!;

        Assert.Contains("## You\n\nread it", md);
        Assert.Contains("- `read_file` README.md ✓", md);
        Assert.Contains("It's a demo.", md);
    }

    [Fact]
    public async Task Export_IsFuseraftsOwnTranscript_WhenItHasOne()
    {
        var (repl, bob, key, _) = await ReadyChatAsync();
        var sessionId = repl.GetSession(bob, key)!.SessionId;
        _cli.Export = id => id == sessionId ? "# From fuseraft\n" : null;

        Assert.Equal("# From fuseraft\n", await repl.ExportAsync(bob, key));
        Assert.Equal([sessionId], _cli.Exported);
        Assert.Contains(bob.Home, _cli.Homes);
    }

    [Fact]
    public async Task Export_OfAChatFuseraftHasNotSaved_WritesWhatThePageShows()
    {
        var (repl, bob, key, _) = await ReadyChatAsync();
        repl.SendMessage(bob, key, "hello");
        _cli.Export = id => throw new fuseraft.Web.Services.Cli.FuseraftCliException($"REPL chat not found: {id}");

        var md = await repl.ExportAsync(bob, key);

        Assert.Contains("## You\n\nhello", md);
    }

    [Fact]
    public async Task Export_ACallThatNeverFinished_IsNotTicked()
    {
        var (repl, bob, key, bridge) = await ReadyChatAsync();
        repl.SendMessage(bob, key, "build it");
        bridge.Send(new { type = "tool_call", id = "c1", name = "shell_run", summary = "make" })
              .Send(new { type = "token", text = "Building." })
              .Send(End());
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Status == ReplStatus.Idle, "the reply to end");

        var md = (await repl.ExportAsync(bob, key))!;

        Assert.Contains("- `shell_run` make ✗", md);
        Assert.DoesNotContain("make ✓", md);
    }

    [Fact]
    public async Task Export_ShellOutputWithBackticks_StaysInItsOwnBlock()
    {
        var (repl, bob, key, bridge) = await ReadyChatAsync();
        repl.SendMessage(bob, key, "!cat notes.md");
        bridge.Send(new { type = "shell_start", command = "cat notes.md" })
              .Send(new { type = "shell_output", text = "```js\nx()\n```" })
              .Send(new { type = "shell_end" });
        await Wait.UntilAsync(() => repl.GetSession(bob, key)!.Status == ReplStatus.Idle, "the command");

        var md = (await repl.ExportAsync(bob, key))!;

        Assert.Contains("````console\n$ cat notes.md\n```js\nx()\n```\n````\n", md);
    }
}
