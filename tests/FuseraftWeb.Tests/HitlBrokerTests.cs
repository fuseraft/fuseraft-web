using fuseraft.Web.Models;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class HitlBrokerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fw-hitl-").FullName;
    private readonly ServerAudit _audit;
    private readonly HitlBroker _broker;

    private static readonly WebUser Bob   = new() { Id = "b1", UserName = "bob", Home = "/h/bob" };
    private static readonly WebUser Carol = new() { Id = "c1", UserName = "carol", Home = "/h/carol" };

    public HitlBrokerTests()
    {
        _audit  = new ServerAudit(Path.Combine(_dir, "audit.jsonl"));
        _broker = new HitlBroker(_audit);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private PendingApproval Ask(string command = "rm -rf build", string? always = null) =>
        _broker.Enqueue(new PendingApproval { SessionId = "s1", OwnerId = Bob.Id, Kind = "shell_command", Command = command, AlwaysLabel = always });

    [Fact]
    public void An_answer_is_recorded_with_who_gave_it_and_what_it_allowed()
    {
        var request = Ask(always: "rm in build");

        _broker.Respond(Bob, new AuditActor(Bob.Id, "bob", "web", "203.0.113.4"), request.Id, true, "always");

        var e = Assert.Single(_audit.Read());
        Assert.Equal((AuditEvents.Approval, AuditEvents.Approved, "ok"), (e.Category, e.Event, e.Outcome));
        Assert.Equal(("bob", "203.0.113.4", "s1", "session:s1"), (e.Actor, e.Address, e.Target, e.Scope));
        Assert.Contains("rm -rf build", e.Detail);
        Assert.Contains("always from now on", e.Detail);
    }

    [Fact]
    public void A_denial_is_recorded_as_denied()
    {
        var request = Ask();

        _broker.Respond(Bob, AuditActor.Of(Bob, "web"), request.Id, false);

        Assert.Equal(AuditEvents.Denied, Assert.Single(_audit.Read()).Event);
    }

    [Fact]
    public void Someone_who_may_not_answer_is_recorded_and_the_request_keeps_waiting()
    {
        var request = Ask();

        _broker.Respond(Carol, AuditActor.Of(Carol, "web"), request.Id, true);

        Assert.True(_broker.IsPending(request.Id));
        var e = Assert.Single(_audit.Read());
        Assert.Equal(("carol", "denied"), (e.Actor, e.Outcome));
        Assert.Contains("not theirs to answer", e.Detail);
    }

    [Fact]
    public void A_session_that_ends_first_records_what_it_was_waiting_on()
    {
        Ask();
        Ask("make deploy");

        _broker.CancelSession("s1");

        var entries = _audit.Read();
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e => Assert.Equal((AuditEvents.Cancelled, "fuseraft-web", "system", "denied"), (e.Event, e.Actor, e.Via, e.Outcome)));
    }

    [Fact]
    public void A_withdrawn_card_leaves_the_audit_alone_because_nothing_was_decided()
    {
        var request = Ask();

        _broker.WithdrawSession("s1");

        Assert.False(_broker.IsPending(request.Id));
        Assert.True(request.Tcs.Task.IsCompleted);
        Assert.Empty(_audit.Read());
    }

    [Fact]
    public void An_answer_to_a_request_already_answered_records_nothing()
    {
        var request = Ask();
        _broker.Respond(Bob, AuditActor.Of(Bob, "web"), request.Id, true);

        _broker.Respond(Bob, AuditActor.Of(Bob, "web"), request.Id, false);

        Assert.Single(_audit.Read());
    }
}
