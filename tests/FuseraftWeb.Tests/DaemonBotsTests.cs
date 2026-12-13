using fuseraft.Web.Services.Audit;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using fuseraft.Web.Models;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Daemons;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

/// <summary>Other machines' bots, read from a stand-in for <c>fuseraft bot serve</c> on a real port.</summary>
public sealed class DaemonBotsTests : IAsyncLifetime
{
    private const string Token = "write-token-0123456789abcdef";
    private static readonly WebUser Admin = new() { Id = "a", UserName = "admin", IsAdmin = true, Home = "/h" };
    private static readonly WebUser Bob   = new() { Id = "b", UserName = "bob", Home = "/h" };

    private WebApplication _machine = null!;
    private readonly List<(string Path, string? Auth, string Body)> _posts = [];
    private bool _botsOnly = true;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _machine = builder.Build();
        _machine.MapGet("/bots", (HttpContext ctx) => ctx.Request.Headers.Authorization == $"Bearer {Token}"
            ? Results.Text("""
                {"protocolVersion":1,"machine":"scott on desktop","project":"/src/app",
                 "crew":{"mode":"here","holder":"scott on desktop"},
                 "bots":[{"name":"medic","personal":false},{"name":"helper","personal":true}],
                 "inbox":[{"bot":"medic","id":"a1","kind":"approval","status":"pending","description":"run `dotnet test`"}],
                 "problems":[]}
                """, "application/json")
            : Results.StatusCode(401));
        _machine.MapPost("/bots/{name}/inbox/{id}", async (HttpContext ctx, string name, string id) =>
        {
            var body = await new StreamReader(ctx.Request.Body).ReadToEndAsync();
            lock (_posts) _posts.Add((ctx.Request.Path, ctx.Request.Headers.Authorization, body));
            return id == "gone"
                ? Results.Json(new { protocolVersion = 1, error = "Item gone is already approved." }, statusCode: 409)
                : Results.Json(new { protocolVersion = 1, item = new { bot = name, id } });
        });
        _machine.MapGet("/bots/{name}/audit", (string name, string? expect) => Results.Text($$"""
            {"protocolVersion":1,"check":{"bot":"{{name}}","intact":{{(expect == "stale" ? "false" : "true")}},"lines":2,"head":"abc123def4567890",
             "problem":{{(expect == "stale" ? "\"cut short\"" : "null")}}},
             "entries":[{"seq":1,"at":"2026-12-07T09:00:00Z","event":"wake","detail":"manual","hash":"x"},
                        {"seq":2,"at":"2026-12-07T09:01:00Z","event":"refused","rule":"deny: shell: rm",
                         "request":{"kind":"shell_command","subject":"rm -rf build"},"hash":"abc123def4567890"}]}
            """, "application/json"));
        await _machine.StartAsync();
    }

    public async Task DisposeAsync() => await _machine.DisposeAsync();

    private string AttachUrl => _machine.Urls.First().Replace("http://", "ws://").TrimEnd('/') + "/attach";

    private async Task<(DaemonService Service, DaemonConnection Daemon)> ConnectAsync(string? token = Token)
    {
        var service = new DaemonService(Array.Empty<DaemonEndpoint>(), new HitlBroker(), () => new HelloTransport(_botsOnly));
        var daemon  = service.Add("desktop", AttachUrl, token, AuditActor.System);
        await service.ConnectAsync(daemon, AuditActor.System);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (daemon.State != DaemonState.Connected)
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException(daemon.Error ?? "never connected");
            await Task.Delay(10);
        }
        return (service, daemon);
    }

    [Theory]
    [InlineData("ws://box:24603/attach", "http://box:24603")]
    [InlineData("wss://box.example/attach", "https://box.example")]
    [InlineData("wss://proxy.example/bots-box/attach/", "https://proxy.example/bots-box")]
    public void The_HTTP_API_is_beside_the_attach_endpoint(string attach, string expected) =>
        Assert.Equal(expected, DaemonBots.BaseUrl(attach));

    [Fact]
    public async Task A_bots_daemon_lists_its_machine_crew_bots_and_inbox()
    {
        var (service, _) = await ConnectAsync();
        using var bots = new DaemonBots(service, NullLogger<DaemonBots>.Instance);

        var m = Assert.Single(await bots.ListAsync(Admin));

        Assert.Null(m.Error);
        Assert.Equal("scott on desktop", m.Bots!.Machine);
        Assert.Equal("here", m.Bots.Crew!.Mode);
        Assert.True(m.Bots.Bots.Single(b => b.Name == "helper").Personal);
        Assert.Equal("a1", Assert.Single(m.Bots.Inbox).Id);
    }

    [Fact]
    public async Task Only_people_the_daemon_allows_see_it()
    {
        var (service, _) = await ConnectAsync();
        using var bots = new DaemonBots(service, NullLogger<DaemonBots>.Instance);

        Assert.Empty(await bots.ListAsync(Bob));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bots.ResolveAsync(Bob, service.Connections.Single().Id, "medic", "a1", "approve", null, false));
    }

    [Fact]
    public async Task A_task_daemon_is_not_asked_for_bots()
    {
        _botsOnly = false;
        var (service, _) = await ConnectAsync();
        using var bots = new DaemonBots(service, NullLogger<DaemonBots>.Instance);

        Assert.Empty(await bots.ListAsync(Admin));
    }

    [Fact]
    public async Task An_answer_is_posted_with_the_daemons_token_and_its_error_is_shown()
    {
        var (service, daemon) = await ConnectAsync();
        using var bots = new DaemonBots(service, NullLogger<DaemonBots>.Instance);

        await bots.ResolveAsync(Admin, daemon.Id, "medic", "a1", "answer", " main ", false);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bots.ResolveAsync(Admin, daemon.Id, "medic", "gone", "approve", null, false));

        var (path, auth, body) = _posts[0];
        Assert.Equal("/bots/medic/inbox/a1", path);
        Assert.Equal($"Bearer {Token}", auth);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(("answer", "main"), (doc.RootElement.GetProperty("action").GetString(), doc.RootElement.GetProperty("text").GetString()));
        Assert.Equal("admin (fuseraft-web)", doc.RootElement.GetProperty("by").GetString());
        Assert.Contains("already approved", refused.Message);
    }

    [Fact]
    public async Task A_refused_read_says_why()
    {
        var (service, _) = await ConnectAsync(token: "wrong-token-0123456789abcdef");
        using var bots = new DaemonBots(service, NullLogger<DaemonBots>.Instance);

        Assert.Contains("401", Assert.Single(await bots.ListAsync(Admin)).Error);
    }

    /// <summary>Says hello, then stays open.</summary>
    private sealed class HelloTransport(bool botsOnly) : IDaemonTransport
    {
        private readonly Channel<string?> _incoming = Channel.CreateUnbounded<string?>();

        public Task ConnectAsync(DaemonEndpoint endpoint, string clientId, CancellationToken cancellationToken)
        {
            _incoming.Writer.TryWrite(JsonSerializer.Serialize(new { type = "hello", protocolVersion = 1, clientId, readOnly = false, bots = botsOnly }));
            return Task.CompletedTask;
        }

        public Task SendLineAsync(string line, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<string?> ReceiveLineAsync(CancellationToken cancellationToken) => await _incoming.Reader.ReadAsync(cancellationToken);

        public ValueTask DisposeAsync()
        {
            _incoming.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task A_bots_audit_log_is_read_with_its_check_against_the_head_seen_last()
    {
        var (service, daemon) = await ConnectAsync();
        using var bots = new DaemonBots(service, NullLogger<DaemonBots>.Instance);

        var audit = await bots.AuditAsync(Admin, daemon.Id, "medic", expect: null);
        var stale = await bots.AuditAsync(Admin, daemon.Id, "medic", expect: "stale");

        Assert.True(audit.Check.Intact);
        Assert.Equal("abc123def4567890", audit.Check.Head);
        Assert.Equal("rm -rf build", audit.Entries[1].Request!.Subject);
        Assert.Equal("deny: shell: rm", audit.Entries[1].Rule);
        Assert.False(stale.Check.Intact);
        Assert.Equal("cut short", stale.Check.Problem);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bots.AuditAsync(Bob, daemon.Id, "medic", null));
    }
}
