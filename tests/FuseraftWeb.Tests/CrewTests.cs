using fuseraft.Web.Services.Audit;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using fuseraft.Web.Models;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Crews;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

/// <summary>Shared crews: who may do what with their bots, enforced on the server whatever the page shows.</summary>
public sealed class CrewTests : IDisposable
{
    private readonly Accounts  _accounts = new();
    private readonly FakeCli   _cli      = new();
    private readonly string    _root     = Directory.CreateTempSubdirectory("fuseraft-web-crews").FullName;
    private readonly string    _data;
    private readonly string    _project;
    private readonly CrewStore _store;
    private readonly CrewHost  _host;

    public CrewTests()
    {
        _data    = Directory.CreateDirectory(Path.Combine(_root, "data")).FullName;
        _project = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        _store   = new CrewStore(_data, _accounts.Audit);
        _host    = new CrewHost(_store, _cli, Unsandboxed) { UseKeychain = false };
    }

    public void Dispose()
    {
        _accounts.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private static readonly IOptions<WebOptions> Unsandboxed = Options.Create(new WebOptions { UnsandboxedCrews = true });

    private static WebUser User(string name) => new() { Id = name, UserName = name, Home = "/h" };

    private static readonly string Inbox = """
        {"protocolVersion":1,"items":[
          {"bot":"ops","id":"a1","kind":"approval","status":"pending","description":"run `terraform apply`","approvers":["owner"]},
          {"bot":"ops","id":"a2","kind":"approval","status":"pending","description":"run `make`","suggestedRule":"shell: make","approvers":[]}]}
        """;

    private (Crew Crew, WebUser Owner, WebUser Operator, WebUser Viewer) Crew()
    {
        var owner    = _accounts.Add("olga");
        var op       = _accounts.Add("omar");
        var viewer   = _accounts.Add("vic");
        var crew     = _store.Create("platform", _project, owner.Id);
        _store.SetMember(crew.Id, op.Id, CrewRole.Operator);
        _store.SetMember(crew.Id, viewer.Id, CrewRole.Viewer);
        _cli.Responses["bot inbox --json"] = Inbox;
        return (crew, owner, op, viewer);
    }

    [Theory]
    [InlineData(CrewRole.Viewer,   "",               false)]
    [InlineData(CrewRole.Operator, "",               true)]
    [InlineData(CrewRole.Operator, "owner",          false)]
    [InlineData(CrewRole.Owner,    "owner",          true)]
    [InlineData(CrewRole.Operator, "operator",       true)]
    [InlineData(CrewRole.Owner,    "operator",       true)]
    [InlineData(CrewRole.Operator, "sam",            true)]
    [InlineData(CrewRole.Operator, "SAM",            true)]
    [InlineData(CrewRole.Operator, "bob",            false)]
    [InlineData(CrewRole.Viewer,   "sam",            false)]
    [InlineData(CrewRole.Operator, "owner,bob",      false)]
    [InlineData(CrewRole.Operator, "viewer",         false)]
    public void Who_may_answer_follows_the_role_and_the_bot_files_approvers(CrewRole role, string approvers, bool may) =>
        Assert.Equal(may, fuseraft.Web.Services.Crews.Crew.MayAnswer(User("sam"), role,
            approvers.Split(',', StringSplitOptions.RemoveEmptyEntries)));

    [Fact]
    public void A_role_name_in_approvers_is_the_role_even_for_an_account_with_that_name() =>
        Assert.False(fuseraft.Web.Services.Crews.Crew.MayAnswer(User("owner"), CrewRole.Operator, ["owner"]));

    [Fact]
    public void A_crew_keeps_an_owner_and_its_project_and_name_are_its_own()
    {
        var (crew, owner, _, _) = Crew();

        Assert.Throws<InvalidOperationException>(() => _store.RemoveMember(crew.Id, owner.Id));
        Assert.Throws<InvalidOperationException>(() => _store.SetMember(crew.Id, owner.Id, CrewRole.Operator));
        Assert.Throws<ArgumentException>(() => _store.Create("PLATFORM", Directory.CreateTempSubdirectory().FullName, owner.Id));
        Assert.Throws<ArgumentException>(() => _store.Create("other", _project, owner.Id));
        Assert.Throws<ArgumentException>(() => _store.Create("nowhere", Path.Combine(_data, "missing"), owner.Id));
        Assert.Equal(CrewRole.Owner, new CrewStore(_data, _accounts.Audit).Find(crew.Id)!.RoleOf(owner.Id));
    }

    [Fact]
    public async Task A_viewer_sees_the_bots_but_answers_nothing()
    {
        var (crew, _, _, viewer) = Crew();
        var bots = await _host.BotsAsync(crew, () => viewer);

        Assert.Equal(2, (await bots.InboxAsync(_project)).Count);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => bots.ApproveAsync(_project, "ops", "a2", always: false, "vic"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => bots.WakeAsync(_project, "ops", null));
        Assert.DoesNotContain(_cli.Queries, q => q.Args[1] is "approve" or "wake");
    }

    [Fact]
    public async Task An_operator_answers_what_names_no_approvers_but_not_what_an_owner_must_and_never_widens_the_bot()
    {
        var (crew, _, op, _) = Crew();
        var bots = await _host.BotsAsync(crew, () => op);
        _cli.Responses["bot approve ops a2 --by omar (fuseraft-web) --json"] = """{"protocolVersion":1,"item":{"id":"a2"}}""";

        await bots.ApproveAsync(_project, "ops", "a2", always: false, by: "someone else");
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => bots.ApproveAsync(_project, "ops", "a1", always: false, "omar"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => bots.ApproveAsync(_project, "ops", "a2", always: true, "omar"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => bots.DenyAsync(_project, "ops", "a1", null, "omar"));

        Assert.Contains("owner", refused.Message);
        Assert.Single(_cli.Queries, q => q.Args[1] == "approve");
        Assert.All(_cli.Queries, q => Assert.Equal(_project, q.Cwd));
    }

    [Fact]
    public async Task An_owner_answers_an_owners_item_and_approves_always_under_their_own_name()
    {
        var (crew, owner, _, _) = Crew();
        var bots = await _host.BotsAsync(crew, () => owner);
        _cli.Responses["bot approve ops a1 --by olga (fuseraft-web) --json"]          = """{"protocolVersion":1,"item":{"id":"a1"}}""";
        _cli.Responses["bot approve ops a2 --always --by olga (fuseraft-web) --json"] = """{"protocolVersion":1,"item":{"id":"a2"}}""";
        _cli.Responses["bot enable ops --by olga (fuseraft-web) --json"]               = """{"protocolVersion":1,"item":{"name":"ops"}}""";

        await bots.ApproveAsync(_project, "ops", "a1", always: false, "olga");
        await bots.ApproveAsync(_project, "ops", "a2", always: true, "olga");
        await bots.EnableAsync(_project, "ops");
    }

    [Fact]
    public async Task A_member_removed_is_refused_at_their_next_action_on_a_page_already_open()
    {
        var (crew, _, op, _) = Crew();
        var bots = await _host.BotsAsync(crew, () => op);
        _cli.Responses["bot wake ops --by omar (fuseraft-web) --json"] = """{"protocolVersion":1,"item":{"id":"r1","outcome":"complete"}}""";
        await bots.WakeAsync(_project, "ops", null);

        new CrewStore(_data, _accounts.Audit).RemoveMember(crew.Id, op.Id);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => bots.WakeAsync(_project, "ops", null));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => bots.ListAsync(_project));
        Assert.False(bots.Can(CrewPermission.View));
    }

    [Fact]
    public async Task A_crews_bots_run_in_its_own_home_with_its_own_key_and_only_in_its_project()
    {
        var (crew, owner, _, _) = Crew();
        await _host.SetModelAsync(crew, new ModelProfile { Id = "p1", Name = "crew", ModelId = "claude-sonnet-5-5", Provider = "anthropic" }, "sk-crew");
        var bots = await _host.BotsAsync(crew, () => owner);

        Assert.Equal(_store.Home(crew.Id), _cli.Homes[^1]);
        Assert.Equal("sk-crew", _cli.Added[^1]["FUSERAFT_PROFILE_p1_KEY"]);
        Assert.Contains(_cli.Runs, r => r.SequenceEqual(["settings", "set", "provider.modelId", "claude-sonnet-5-5"]));
        Assert.Contains(_cli.Runs, r => r.SequenceEqual(["settings", "set", "provider.apiKeyEnvVar", "FUSERAFT_PROFILE_p1_KEY"]));
        Assert.Contains(_cli.Runs, r => r.SequenceEqual(["settings", "set", "provider.endpoint", ""]));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => bots.ListAsync(_data));
    }

    [Fact]
    public async Task The_ticker_runs_each_crew_with_a_model_in_its_project_and_records_how_it_went()
    {
        var (crew, _, _, _) = Crew();
        var idle   = _store.Create("idle", Directory.CreateDirectory(Path.Combine(_root, "idle")).FullName, crew.Members[0].UserId);
        var ticker = new CrewTicker(_host, Options.Create(new WebOptions()), NullLogger<CrewTicker>.Instance);
        await _host.SetModelAsync(crew, new ModelProfile { Id = "p1", ModelId = "m" }, "k");

        await ticker.TickAsync();

        var tick = Assert.Single(_cli.RunsIn);
        Assert.Equal(["bot", "tick"], tick.Args);
        Assert.Equal(_project, tick.Cwd);
        Assert.Null(_host.LastTick(crew.Id)!.Error);
        Assert.Null(_host.LastTick(idle.Id));
    }

    [Fact]
    public async Task Only_admins_and_the_crews_owners_manage_it_and_only_members_open_its_bots()
    {
        var (crew, owner, op, _) = Crew();
        CrewService For(WebUser u) => new(_host, new FixedUser(u, _accounts).Current, _accounts.Store);

        Assert.Throws<UnauthorizedAccessException>(() => For(op).SetMember(crew.Id, "vic", CrewRole.Owner));
        Assert.Throws<UnauthorizedAccessException>(() => For(owner).Create("another", _project));
        For(owner).SetMember(crew.Id, "vic", CrewRole.Operator);
        Assert.Equal(CrewRole.Operator, _store.Find(crew.Id)!.RoleOf(_accounts.Store.FindByName("vic")!.Id));

        var admin = _accounts.Alice;
        _accounts.Store.Update(admin.Id, u => u.IsAdmin = true, AuditActor.System);
        Assert.True(For(admin).CanManage(crew.Id));
        Assert.Null(For(admin).Find(crew.Id)!.Role);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => For(admin).BotsAsync(crew.Id));
        Assert.Equal(["platform"], For(op).Visible().Select(v => v.Crew.Name));
    }

    [Fact]
    public async Task A_saved_key_isnt_sent_to_a_new_endpoint_without_being_entered_again()
    {
        var (crew, owner, _, _) = Crew();
        var service = new CrewService(_host, new FixedUser(owner, _accounts).Current, _accounts.Store);
        await service.SetModelAsync(crew.Id, new ModelProfile { Id = "p1", ModelId = "m", Provider = "openai", Endpoint = "https://api.example.com/v1" }, "sk-crew");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.SetModelAsync(crew.Id, new ModelProfile { Id = "p1", ModelId = "m", Provider = "openai", Endpoint = "https://elsewhere.example/v1" }, null));
        await service.SetModelAsync(crew.Id, new ModelProfile { Id = "p1", ModelId = "m2", Provider = "openai", Endpoint = "https://api.example.com/v1" }, null);

        Assert.Equal("m2", (await _host.ModelAsync(crew.Id))!.ModelId);
        Assert.Equal("https://api.example.com/v1", (await _host.ModelAsync(crew.Id))!.Endpoint);
        Assert.Equal("sk-crew", await _host.Profiles(crew.Id).GetKeyAsync("p1"));
    }

    [Fact]
    public async Task Without_the_sandbox_a_crews_bots_dont_run_unless_the_server_allows_it()
    {
        var (crew, owner, _, _) = Crew();
        var host    = new CrewHost(_store, _cli) { UseKeychain = false };
        var service = new CrewService(host, new FixedUser(owner, _accounts).Current, _accounts.Store);
        await host.SetModelAsync(crew, new ModelProfile { Id = "p1", ModelId = "m" }, "k");

        var refused = await Assert.ThrowsAsync<fuseraft.Web.Services.Cli.FuseraftCliException>(() => service.BotsAsync(crew.Id));
        Assert.Contains("only in the sandbox", refused.Message);
        Assert.NotNull(service.Refusal);
        await new CrewTicker(host, Options.Create(new WebOptions()), NullLogger<CrewTicker>.Instance).TickAsync();
        Assert.Empty(_cli.RunsIn);

        await _host.BotsAsync(crew, () => owner);
        Assert.True(_cli.AskedIsolated);
    }

    [Fact]
    public void A_crews_project_cant_hold_or_be_in_the_servers_data()
    {
        var owner = _accounts.Add("olga");
        Assert.Throws<ArgumentException>(() => _store.Create("inside", Directory.CreateDirectory(Path.Combine(_data, "x")).FullName, owner.Id));
        Assert.Throws<ArgumentException>(() => _store.Create("data", _data, owner.Id));
        var above = Assert.Throws<ArgumentException>(() => _store.Create("above", _root, owner.Id));
        Assert.Contains("data directory", above.Message);
        Assert.Throws<ArgumentException>(() => _store.Create("root", Path.GetPathRoot(_root)!, owner.Id));
    }

    [Fact]
    public async Task A_tick_that_runs_too_long_is_stopped_and_says_so()
    {
        var (crew, _, _, _) = Crew();
        var host = new CrewHost(_store, _cli, Unsandboxed) { UseKeychain = false, TickLimit = TimeSpan.FromMilliseconds(50) };
        await host.SetModelAsync(crew, new ModelProfile { Id = "p1", ModelId = "m" }, "k");
        _cli.Hang = new TaskCompletionSource();

        await new CrewTicker(host, Options.Create(new WebOptions()), NullLogger<CrewTicker>.Instance).TickAsync()
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Contains("CrewTickMinutes", host.LastTick(crew.Id)!.Error);
    }

    [Fact]
    public async Task Changes_to_a_crew_are_recorded_with_who_made_them_and_removing_it_deletes_its_key()
    {
        var (crew, owner, op, _) = Crew();
        var admin = _accounts.Alice;
        _accounts.Store.Update(admin.Id, u => u.IsAdmin = true, AuditActor.System);
        CrewService For(WebUser u) => new(_host, new FixedUser(u, _accounts).Current, _accounts.Store);

        For(owner).SetMember(crew.Id, "omar", CrewRole.Owner);
        For(owner).SetMember(crew.Id, "omar", CrewRole.Owner);
        For(owner).RemoveMember(crew.Id, _accounts.Store.FindByName("vic")!.Id);
        await For(owner).SetModelAsync(crew.Id, new ModelProfile { Id = "p1", ModelId = "m", Provider = "openai" }, "sk-secret");

        var changes = For(op).Changes(crew.Id);
        Assert.Equal(["set the model to m, with a new key", "removed vic", "made omar an owner (was an operator)"],
            changes.Select(c => c.Change));
        Assert.All(changes, c => Assert.Equal("olga", c.By));
        Assert.DoesNotContain("sk-secret", File.ReadAllText(_accounts.Audit.Path));
        Assert.False(File.Exists(Path.Combine(_store.Folder(crew.Id), "changes.jsonl")));
        var logged = _accounts.Audit.Recent(10, e => e.Scope == CrewStore.Scope(crew.Id));
        Assert.Equal(["crewModelSet", "memberRemoved", "memberRoleChanged"], logged.Select(e => e.Event));
        Assert.All(logged, e => Assert.Equal((AuditEvents.Crew, crew.Name), (e.Category, e.Target)));
        Assert.Empty(For(_accounts.Add("stranger")).Changes(crew.Id));

        await For(admin).DeleteAsync(crew.Id);

        Assert.Null(_store.Find(crew.Id));
        Assert.Null(await _host.Profiles(crew.Id).GetKeyAsync("p1"));
        Assert.Equal("removed the crew", _store.Changes(crew.Id)[0].Change);
    }

    [Fact]
    public async Task Removing_a_bot_from_a_crew_is_recorded_with_who_did_it()
    {
        var (crew, owner, _, _) = Crew();
        var bots = await _host.BotsAsync(crew, () => owner);

        await bots.RemoveAsync(_project, "ops");

        Assert.Equal("removed bot ops", _store.Changes(crew.Id)[0].Change);
        Assert.Equal("olga", _store.Changes(crew.Id)[0].By);
        Assert.Equal(AuditEvents.BotRemoved, _accounts.Audit.Recent(1)[0].Event);
    }

    /// <summary>A signed-in <see cref="CurrentUser"/> for one account.</summary>
    private sealed class FixedUser(WebUser user, Accounts accounts)
    {
        public CurrentUser Current { get; } = new(new State(user), new Microsoft.AspNetCore.Http.HttpContextAccessor(), accounts.Store,
            new TwoStepService(accounts.Store, new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(),
                Microsoft.Extensions.Options.Options.Create(new fuseraft.Web.Services.Users.AuthOptions()), accounts.Audit));

        private sealed class State(WebUser user) : Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider
        {
            public override Task<Microsoft.AspNetCore.Components.Authorization.AuthenticationState> GetAuthenticationStateAsync() =>
                Task.FromResult(new Microsoft.AspNetCore.Components.Authorization.AuthenticationState(UserClaims.Principal(user, "password")));
        }
    }
}
