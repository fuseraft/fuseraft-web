using fuseraft.Web.Models;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Crews;
using fuseraft.Web.Services.Daemons;
using Microsoft.Extensions.Logging.Abstractions;

namespace FuseraftWeb.Tests;

/// <summary>Bot audit logs the CLI wrote (fuseraft 1.46), shared by the tests that read them.</summary>
internal static class BotLogs
{
    public static readonly string[] Cli =
    [
        """{"seq":1,"at":"1970-01-01T00:01:00+00:00","event":"allowed","request":{"kind":"shell_command","subject":"echo 1"},"rule":"allow: shell: echo","prev":"0000000000000000000000000000000000000000000000000000000000000000","hash":"d02e8b8f4692313fe32d84a01fd61299c6dc9b80bb73073700c98eedef7acf0c"}""",
        """{"seq":2,"at":"1970-01-01T00:02:00+00:00","event":"allowed","request":{"kind":"shell_command","subject":"echo 2"},"rule":"allow: shell: echo","prev":"d02e8b8f4692313fe32d84a01fd61299c6dc9b80bb73073700c98eedef7acf0c","hash":"545eed94edf877f6913219ed1e9700d75b4549aea802d9c3d4d76efe684cdb4a"}""",
        """{"seq":3,"at":"1970-01-01T00:03:00+00:00","event":"allowed","request":{"kind":"shell_command","subject":"echo 3"},"rule":"allow: shell: echo","prev":"545eed94edf877f6913219ed1e9700d75b4549aea802d9c3d4d76efe684cdb4a","hash":"04106c16d9ce7a7ab1b6cef56448a952f0479ca453cdf95154a72192f7d9907f"}""",
    ];

    public const string CliHead = "04106c16d9ce7a7ab1b6cef56448a952f0479ca453cdf95154a72192f7d9907f";

    /// <summary>Writes the log where the CLI keeps a bot's, under <paramref name="home"/> for a bot of <paramref name="project"/>.</summary>
    public static string Put(string home, string project, string bot, IEnumerable<string>? lines = null)
    {
        var path = AuditFiles.BotLog(home, project, bot);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, lines ?? Cli);
        return path;
    }
}

public sealed class AuditSourcesTests : IDisposable
{
    private readonly Accounts _accounts = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("fw-audit-sources").FullName;
    private readonly AuditWitness _witness;
    private readonly CrewStore _crews;
    private readonly DaemonService _daemons;
    private readonly DaemonBots _daemonBots;
    private readonly AuditSources _sources;

    public AuditSourcesTests()
    {
        _witness    = new AuditWitness(Path.Combine(_dir, "heads.json"));
        _crews      = new CrewStore(Path.Combine(_dir, "data"), _accounts.Audit);
        _daemons    = new DaemonService([], new HitlBroker(), () => throw new InvalidOperationException("no daemons here"));
        _daemonBots = new DaemonBots(_daemons, NullLogger<DaemonBots>.Instance);
        _sources    = new AuditSources(_accounts.Audit, _accounts.Store, _crews, _daemonBots, _witness);
    }

    private string Project(string name) => Directory.CreateDirectory(Path.Combine(_dir, "projects", name)).FullName;

    private string Slug(string name) => AuditFiles.ProjectSlug(Path.Combine(_dir, "projects", name));

    public void Dispose()
    {
        _daemonBots.Dispose();
        _accounts.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void The_bot_folder_is_named_the_way_the_CLI_names_it()
    {
        Assert.Equal("srv-site-a", AuditFiles.ProjectSlug("/srv/Site-A"));
        Assert.EndsWith(Path.Combine("bots", "srv-site-a", "ops", "audit.jsonl"), AuditFiles.BotLog("/h", "/srv/Site-A", "ops"));
    }

    [Fact]
    public async Task An_admin_reads_the_server_log_every_persons_bots_and_every_crews()
    {
        var bob  = _accounts.Add("bob");
        var crew = _crews.Create("Design", Project("design"), bob.Id);
        BotLogs.Put(_accounts.Alice.Home, "/srv/site", "ops");
        BotLogs.Put(bob.Home, "/srv/site", "ops");
        BotLogs.Put(_crews.Home(crew.Id), Project("design"), "triage");

        var all = await _sources.AllAsync(_accounts.Alice);

        Assert.Equal(["server", "bot:user:alice:srv-site/ops", "bot:user:bob:srv-site/ops", $"bot:crew:{crew.Id}:{Slug("design")}/triage"],
            all.Select(s => s.Id));
        Assert.Equal("triage · crew Design", all[3].Label);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _sources.AllAsync(bob));
    }

    [Fact]
    public async Task A_bot_is_labelled_with_its_project_folder_when_it_is_in_a_workspace_root()
    {
        var bob = _accounts.Add("bob", roots: [Path.Combine(_dir, "projects")]);
        BotLogs.Put(bob.Home, Project("site"), "ops");
        BotLogs.Put(bob.Home, "/var/lib/some/very/long/place/elsewhere", "ops");

        var labels = (await _sources.AllAsync(_accounts.Alice)).Select(s => s.Label).ToList();

        Assert.Contains("ops · bob · site", labels);
        Assert.Contains("ops · bob · …-some-very-long-place-elsewhere", labels);
    }

    [Fact]
    public async Task A_bot_is_labelled_with_the_project_the_CLI_recorded_outside_every_workspace_root()
    {
        const string project = "/var/lib/some/very/long/place/acme-api";
        BotLogs.Put(_accounts.Alice.Home, project, "builder");
        File.WriteAllText(Path.Combine(_accounts.Alice.Home, "bots", AuditFiles.ProjectSlug(project), "project.json"),
            $$"""{ "path": "{{project}}" }""");

        var labels = (await _sources.AllAsync(_accounts.Alice)).Select(s => s.Label).ToList();

        Assert.Contains("builder · alice · acme-api", labels);
    }

    [Fact]
    public async Task A_crews_view_is_its_changes_and_its_bots_only()
    {
        var bob   = _accounts.Add("bob");
        var mine  = _crews.Create("Design", Project("design"), bob.Id);
        var other = _crews.Create("Ops", Project("ops"), bob.Id);
        BotLogs.Put(_crews.Home(mine.Id), Project("design"), "triage");
        BotLogs.Put(_crews.Home(other.Id), Project("ops"), "pager");
        _accounts.Audit.Record(AuditEvents.Auth, AuditEvents.SignIn, AuditActor.System, "bob");
        _crews.Record(mine.Id, AuditActor.System, AuditEvents.MemberAdded, "added carol as a viewer");
        _crews.Record(other.Id, AuditActor.System, AuditEvents.MemberAdded, "added dave as a viewer");

        var sources = _sources.Crew(mine.Id);
        var rows = await new AuditTimeline(sources, new AuditQuery()).NextAsync(100);

        Assert.Equal(["server", $"bot:crew:{mine.Id}:{Slug("design")}/triage"], sources.Select(s => s.Id));
        Assert.DoesNotContain(rows, r => r.Event == AuditEvents.SignIn || r.Target == "pager");
        Assert.Equal(["added carol as a viewer"], rows.Where(r => r.SourceId == "server").Select(r => r.Detail));
        Assert.All(rows.Where(r => r.SourceId == "server"), r => Assert.Equal(CrewStore.Scope(mine.Id), r.Scope));
        Assert.Contains(rows, r => r.Target == "triage");
        Assert.Null(sources[0].Written());
    }

    [Fact]
    public async Task A_bot_line_reads_as_what_its_rules_did()
    {
        var path = BotLogs.Put(_dir, "/srv/site", "ops");
        var source = new BotFileAuditSource("bot:x", "ops", "ops", path, _witness, _ => false);

        var rows = await source.PageAsync(2, _ => true, before: null);

        Assert.Equal([3L, 2], rows.Select(r => r.Seq));
        Assert.Equal(("bot", "allowed", "ok", "ops", "rules", "ops", "run echo 3 (rule: allow: shell: echo)"),
            (rows[0].Category, rows[0].Event, rows[0].Outcome, rows[0].Actor, rows[0].Via, rows[0].Target, rows[0].Detail));
        Assert.Equal([1L], (await source.PageAsync(5, _ => true, before: 2)).Select(r => r.Seq));
    }

    [Fact]
    public async Task A_bot_log_cut_short_since_this_server_looked_fails_and_can_be_trusted_again()
    {
        var path = BotLogs.Put(_dir, "/srv/site", "ops");
        var source = new BotFileAuditSource("bot:x", "ops", "ops", path, _witness, _ => false);
        Assert.True((await source.CheckAsync()).Check.Intact);

        File.WriteAllLines(path, BotLogs.Cli[..2]);
        var check = await source.CheckAsync();

        Assert.False(check.Check.Intact);
        Assert.True(AuditChain.CanTrust(check.Check.Problem));
        _witness.Forget(check.WitnessKey!);
        _witness.Saw(check.WitnessKey!, check.Check with { Intact = true, Problem = null });
        Assert.True((await source.CheckAsync()).Check.Intact);
    }

    [Fact]
    public async Task A_head_kept_under_the_old_key_is_still_expected()
    {
        var path = BotLogs.Put(_dir, "/srv/site", "ops", BotLogs.Cli[..2]);
        var legacy = AuditWitness.Local("/srv/site", "ops");
        _witness.Saw(legacy, new WireBotAuditCheck { Intact = true, Head = BotLogs.CliHead });

        var source = new BotFileAuditSource("bot:x", "ops", "ops", path, _witness, k => AuditWitness.IsLocal(k, "srv-site", "ops"));

        Assert.False((await source.CheckAsync()).Check.Intact);
        Assert.False(AuditWitness.IsLocal(legacy, "srv-site", "other"));
    }
}

public sealed class AuditTimelineTests
{
    private sealed class Fake(string id, params (long Seq, int Minute)[] lines) : IAuditSource
    {
        public string  Id    => id;
        public string  Label => id;
        public IEnumerable<string>? Written() => null;
        public IReadOnlyList<string>? Files => null;
        public int     Reads { get; private set; }

        public Task<IReadOnlyList<AuditRow>> PageAsync(int count, Func<AuditRow, bool> where, long? before, CancellationToken ct = default)
        {
            Reads++;
            return Task.FromResult<IReadOnlyList<AuditRow>>([.. lines.OrderByDescending(l => l.Seq)
                .Where(l => before is not { } b || l.Seq < b)
                .Select(l => new AuditRow { SourceId = id, Source = id, Seq = l.Seq, At = DateTimeOffset.UnixEpoch.AddMinutes(l.Minute), Event = "e" })
                .Where(where).Take(count)]);
        }

        public Task<AuditSourceCheck> CheckAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Pages_merge_every_log_newest_first_without_losing_or_repeating_a_line()
    {
        var a = new Fake("a", [.. Enumerable.Range(1, 9).Select(i => ((long)i, i * 2))]);
        var b = new Fake("b", [.. Enumerable.Range(1, 6).Select(i => ((long)i, i * 3))]);
        var timeline = new AuditTimeline([a, b], new AuditQuery());

        var seen = new List<AuditRow>();
        while (true)
        {
            seen.AddRange(await timeline.NextAsync(4));
            if (!timeline.More) break;
        }

        Assert.Equal(15, seen.Count);
        Assert.Equal(15, seen.Select(r => (r.SourceId, r.Seq)).Distinct().Count());
        Assert.Equal(seen.OrderByDescending(r => r.At).Select(r => r.At), seen.Select(r => r.At));
    }

    [Fact]
    public async Task The_log_filter_reads_only_that_log()
    {
        var a = new Fake("a", (1, 1));
        var b = new Fake("b", (1, 2));

        var rows = await new AuditTimeline([a, b], new AuditQuery { Source = "a" }).NextAsync(10);

        Assert.Equal(["a"], rows.Select(r => r.SourceId));
        Assert.Equal(0, b.Reads);
    }
}
