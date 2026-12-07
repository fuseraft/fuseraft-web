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
    private readonly string    _data     = Directory.CreateTempSubdirectory("fuseraft-web-crews").FullName;
    private readonly string    _project;
    private readonly CrewStore _store;
    private readonly CrewHost  _host;

    public CrewTests()
    {
        _project = Directory.CreateDirectory(Path.Combine(_data, "repo")).FullName;
        _store   = new CrewStore(_data);
        _host    = new CrewHost(_store, _cli) { UseKeychain = false };
    }

    public void Dispose()
    {
        _accounts.Dispose();
        Directory.Delete(_data, recursive: true);
    }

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
        Assert.Equal(CrewRole.Owner, new CrewStore(_data).Find(crew.Id)!.RoleOf(owner.Id));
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

        new CrewStore(_data).RemoveMember(crew.Id, op.Id);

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
        var idle   = _store.Create("idle", Directory.CreateTempSubdirectory().FullName, crew.Members[0].UserId);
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
        CrewService For(WebUser u) => new(_host, new FixedUser(u, _accounts.Store).Current, _accounts.Store);

        Assert.Throws<UnauthorizedAccessException>(() => For(op).SetMember(crew.Id, "vic", CrewRole.Owner));
        Assert.Throws<UnauthorizedAccessException>(() => For(owner).Create("another", _project));
        For(owner).SetMember(crew.Id, "vic", CrewRole.Operator);
        Assert.Equal(CrewRole.Operator, _store.Find(crew.Id)!.RoleOf(_accounts.Store.FindByName("vic")!.Id));

        var admin = _accounts.Alice;
        _accounts.Store.Update(admin.Id, u => u.IsAdmin = true);
        Assert.True(For(admin).CanManage(crew.Id));
        Assert.Null(For(admin).Find(crew.Id)!.Role);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => For(admin).BotsAsync(crew.Id));
        Assert.Equal(["platform"], For(op).Visible().Select(v => v.Crew.Name));
    }

    [Fact]
    public async Task A_saved_key_isnt_sent_to_a_new_endpoint_without_being_entered_again()
    {
        var (crew, owner, _, _) = Crew();
        var service = new CrewService(_host, new FixedUser(owner, _accounts.Store).Current, _accounts.Store);
        await service.SetModelAsync(crew.Id, new ModelProfile { Id = "p1", ModelId = "m", Provider = "openai", Endpoint = "https://api.example.com/v1" }, "sk-crew");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.SetModelAsync(crew.Id, new ModelProfile { Id = "p1", ModelId = "m", Provider = "openai", Endpoint = "https://elsewhere.example/v1" }, null));
        await service.SetModelAsync(crew.Id, new ModelProfile { Id = "p1", ModelId = "m2", Provider = "openai", Endpoint = "https://api.example.com/v1" }, null);

        Assert.Equal("m2", (await _host.ModelAsync(crew.Id))!.ModelId);
        Assert.Equal("https://api.example.com/v1", (await _host.ModelAsync(crew.Id))!.Endpoint);
        Assert.Equal("sk-crew", await _host.Profiles(crew.Id).GetKeyAsync("p1"));
    }

    /// <summary>A signed-in <see cref="CurrentUser"/> for one account.</summary>
    private sealed class FixedUser(WebUser user, UserStore users)
    {
        public CurrentUser Current { get; } = new(new State(user), new Microsoft.AspNetCore.Http.HttpContextAccessor(), users);

        private sealed class State(WebUser user) : Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider
        {
            public override Task<Microsoft.AspNetCore.Components.Authorization.AuthenticationState> GetAuthenticationStateAsync() =>
                Task.FromResult(new Microsoft.AspNetCore.Components.Authorization.AuthenticationState(UserClaims.Principal(user, "password")));
        }
    }
}
