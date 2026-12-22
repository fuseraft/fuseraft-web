using fuseraft.Web.Services;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class BotServiceTests
{
    private readonly FakeCli _cli = new();
    private readonly BotService _bots;

    public BotServiceTests() =>
        _bots = new BotService(_cli, WorkspaceAccess.For(new WebUser { Id = "u1", UserName = "bob", Home = "/h", WorkspaceRoots = ["/srv/bob"] }));

    [Fact]
    public async Task Bots_are_listed_in_the_project_they_belong_to()
    {
        _cli.Responses["bot list --json"] = """
            {"protocolVersion":1,"items":[{"name":"medic","description":"Keeps main green","goal":"CI passes","tools":null,
             "triggers":[{"kind":"event","event":"ciFailed","description":"a failed CI run"}],"allow":["shell: dotnet test"],
             "ask":["shell: gh release"],"deny":["path: infra/**"],"workspace":"worktree","budget":{"maxWakesPerDay":24,"maxAudits":5,"maxMinutes":30},"paused":false,"busy":null,
             "wakesToday":2,"lastRun":{"id":"r1","trigger":"a failed CI run","startedAt":"2026-12-06T10:00:00Z","outcome":"timedOut"},
             "pendingInbox":1,"unreadMail":0,"sessionId":"s9","sourcePath":"/srv/bob/p/.fuseraft/bots/medic.md"}]}
            """;

        var bot = Assert.Single(await _bots.ListAsync("/srv/bob/p"));

        Assert.Equal(Path.GetFullPath("/srv/bob/p"), _cli.Queries[0].Cwd);
        Assert.Equal("ciFailed", bot.Triggers[0].Event);
        Assert.Null(bot.Tools);
        Assert.True(bot.LastRun!.Failed);
        Assert.Equal("s9", bot.SessionId);
        Assert.Equal(["shell: gh release"], bot.Ask);
        Assert.Equal(["path: infra/**"], bot.Deny);
    }

    [Fact]
    public async Task A_project_outside_the_users_workspaces_is_refused()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _bots.ListAsync("/srv/alice/p"));
        Assert.Empty(_cli.Queries);
    }

    [Fact]
    public async Task New_bot_passes_only_what_was_asked()
    {
        _cli.Responses["bot new medic --description Keeps main green --goal CI passes --tools * --event ciFailed --allow shell: dotnet test --worktree --json"] =
            """{"protocolVersion":1,"item":{"name":"medic"}}""";

        var bot = await _bots.CreateAsync("/srv/bob/p", new NewBot
        {
            Name = " medic ", Description = "Keeps main green", Goal = "CI passes", FullTools = true,
            Events = ["ciFailed"], Allow = ["shell: dotnet test", " "], Worktree = true,
        });

        Assert.Equal("medic", bot.Name);
        Assert.Equal(Path.GetFullPath("/srv/bob/p"), _cli.Queries[0].Cwd);
    }

    [Fact]
    public async Task Inbox_answers_name_the_bot_and_item_and_who_answered()
    {
        _cli.Responses["bot approve medic a1 --always --by bob (fuseraft-web) --json"] = """{"protocolVersion":1,"item":{"id":"a1","ruleAddedTo":"/srv/bob/p/.fuseraft/bots/medic.md"}}""";
        _cli.Responses["bot deny medic a2 --by bob (fuseraft-web) --json"]             = """{"protocolVersion":1,"item":{"id":"a2"}}""";
        _cli.Responses["bot answer medic q1 Fix them --by bob (fuseraft-web) --json"]  = """{"protocolVersion":1,"item":{"id":"q1"}}""";

        Assert.EndsWith("medic.md", (await _bots.ApproveAsync("/srv/bob/p", "medic", "a1", always: true, "bob")).RuleAddedTo);
        await _bots.DenyAsync("/srv/bob/p", "medic", "a2", "  ", "bob");
        await _bots.AnswerAsync("/srv/bob/p", "medic", "q1", " Fix them ", "bob");

        Assert.Equal(3, _cli.Queries.Count);
    }

    [Fact]
    public async Task A_wake_that_did_not_run_says_why()
    {
        _cli.Responses["bot wake medic --json"] = """{"protocolVersion":1,"error":"medic is paused."}""";
        var ex = await Assert.ThrowsAsync<fuseraft.Web.Services.Cli.FuseraftCliException>(() => _bots.WakeAsync("/srv/bob/p", "medic", null));
        Assert.Contains("paused", ex.Message);
    }

    [Fact]
    public async Task Enabling_a_bot_runs_bot_enable_in_its_project()
    {
        _cli.Responses["bot enable medic --json"] = """{"protocolVersion":1,"item":{"name":"medic","enablement":"enabled"}}""";

        var bot = await _bots.EnableAsync("/srv/bob/p", "medic");

        Assert.Equal(Path.GetFullPath("/srv/bob/p"), _cli.Queries[0].Cwd);
        Assert.False(bot.NeedsEnabling);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _bots.EnableAsync("/srv/alice/p", "medic"));
    }

    [Fact]
    public async Task A_bot_from_an_older_cli_counts_as_enabled_and_a_changed_one_doesnt()
    {
        _cli.Responses["bot list --json"] = """
            {"protocolVersion":1,"items":[{"name":"old","allow":["shell"]},{"name":"new","enablement":"changed","allow":["write_file"],
             "budget":{"maxWakesPerDay":24,"maxAudits":5,"maxMinutes":30,"maxTokens":6000000,"maxTokensPerDay":30000000},"tokensToday":1200}]}
            """;

        var bots = await _bots.ListAsync("/srv/bob/p");

        Assert.False(bots[0].NeedsEnabling);
        Assert.True(bots[0].AnyShell);
        Assert.True(bots[1].NeedsEnabling);
        Assert.False(bots[1].AnyShell);
        Assert.Equal(6_000_000, bots[1].Budget.MaxTokens);
        Assert.Equal(1_200, bots[1].TokensToday);
    }

    [Fact]
    public async Task The_audit_log_and_its_check_against_the_last_head_come_from_bot_audit()
    {
        _cli.Responses["bot audit medic -n 100 --json"] = """{"protocolVersion":1,"items":[{"seq":1,"event":"wake","detail":"manual","hash":"h1"}]}""";
        _cli.Responses["bot audit medic --verify --expect h0 --json"] =
            """{"protocolVersion":1,"item":{"bot":"medic","intact":false,"lines":1,"head":"h1","problem":"cut short"}}""";

        var audit = await _bots.AuditAsync("/srv/bob/p", "medic", expect: "h0");

        Assert.Equal("wake", Assert.Single(audit.Entries).Event);
        Assert.False(audit.Check.Intact);
        Assert.Equal("cut short", audit.Check.Problem);
    }

    [Fact]
    public async Task A_bots_teams_and_its_wakes_team_runs_are_read()
    {
        _cli.Responses["bot list --json"] = """
            {"protocolVersion":1,"items":[{"name":"builder","description":"d","goal":"g","triggers":[],"allow":[],
             "budget":{"maxWakesPerDay":24,"maxAudits":5,"maxMinutes":30,"maxTeamMinutes":90},
             "teams":[{"name":"swe","path":"/srv/bob/p/.fuseraft/config/swe.yaml"}],
             "lastRun":{"id":"r1","trigger":"manual","startedAt":"2026-12-21T10:00:00Z","outcome":"complete",
               "teamRuns":[{"team":"swe","task":"Add a flag","startedAt":"2026-12-21T10:00:05Z","endedAt":"2026-12-21T10:03:05Z",
                 "sessionId":"t1","outcome":"overBudget","turns":3,"inputTokens":9000,"outputTokens":1000,
                 "denied":["git push (team swe)"],"eventsPath":"/h/.fuseraft/bots/p/builder/runs/r1/team-1.jsonl","error":"Stopped"}]},
             "sourcePath":"/srv/bob/p/.fuseraft/bots/builder.md"}]}
            """;

        var bot = Assert.Single(await _bots.ListAsync("/srv/bob/p"));

        Assert.Equal(("swe", 90), (Assert.Single(bot.Teams).Name, bot.Budget.MaxTeamMinutes));
        var team = Assert.Single(bot.LastRun!.TeamRuns);
        Assert.Equal(("overBudget", 3, 10_000L, "t1"), (team.Outcome, team.Turns, team.InputTokens + team.OutputTokens, team.SessionId));
        Assert.Equal(["git push (team swe)"], team.Denied);
        Assert.Equal("3 min", fuseraft.Web.Components.Shared.BotTeamRuns.Duration(team));
    }

    [Fact]
    public async Task A_bot_from_an_older_cli_has_no_teams()
    {
        _cli.Responses["bot list --json"] = """
            {"protocolVersion":1,"items":[{"name":"medic","description":"d","goal":"g","triggers":[],"allow":[],
             "budget":{"maxWakesPerDay":24,"maxAudits":5,"maxMinutes":30},
             "lastRun":{"id":"r1","trigger":"manual","startedAt":"2026-12-21T10:00:00Z","outcome":"complete"},"sourcePath":"/srv/bob/p/.fuseraft/bots/medic.md"}]}
            """;

        var bot = Assert.Single(await _bots.ListAsync("/srv/bob/p"));

        Assert.Empty(bot.Teams);
        Assert.Empty(bot.LastRun!.TeamRuns);
        Assert.Equal(0, bot.Budget.MaxTeamMinutes);
    }
}
