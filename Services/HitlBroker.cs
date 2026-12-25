using System.Collections.Concurrent;
using fuseraft.Web.Models;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services;

/// <summary>
/// Holds every approval a fuseraft process is waiting on, for the HITL page (and the REPL page) to
/// answer. Each request parks its process's <see cref="ApprovalRelay"/> until someone responds. Pages see and
/// answer only what their user may (<see cref="WebUser.CanAccess"/>); the unfiltered members are for the services.
/// </summary>
public sealed class HitlBroker(ServerAudit? audit = null)
{
    private readonly ConcurrentDictionary<Guid, PendingApproval> _pending = new();

    public event Action? PendingChanged;
    /// <summary>Fired once for each new request, after <see cref="PendingChanged"/>.</summary>
    public event Action<PendingApproval>? Added;

    public IReadOnlyCollection<PendingApproval> GetPending() =>
        _pending.Values.OrderBy(p => p.Created).ToList();

    public IReadOnlyCollection<PendingApproval> GetPending(string sessionId) =>
        _pending.Values.Where(p => p.SessionId == sessionId).OrderBy(p => p.Created).ToList();

    public bool IsPending(Guid id) => _pending.ContainsKey(id);

    public IReadOnlyCollection<PendingApproval> GetPending(WebUser user) =>
        _pending.Values.Where(p => user.CanAccess(p.OwnerId)).OrderBy(p => p.Created).ToList();

    public IReadOnlyCollection<PendingApproval> GetPending(WebUser user, string sessionId) =>
        GetPending(sessionId).Where(p => user.CanAccess(p.OwnerId)).ToList();

    /// <summary>Answers a request for <paramref name="user"/>, recorded as <paramref name="by"/>; one they may not answer is left waiting.</summary>
    /// <param name="answer">"always" or "never", when the request offered it.</param>
    public void Respond(WebUser user, AuditActor by, Guid id, bool approved, string? answer = null)
    {
        if (!_pending.TryGetValue(id, out var req)) return;
        if (!user.CanAccess(req.OwnerId))
        {
            Record(req, by, approved, "denied", "not theirs to answer");
            return;
        }
        if (Answer(id, approved, answer) is { } answered) Record(answered, by, approved, "ok", null);
    }

    public PendingApproval Enqueue(PendingApproval request)
    {
        _pending[request.Id] = request;
        PendingChanged?.Invoke();
        Added?.Invoke(request);
        return request;
    }

    /// <summary>Answers without a person, for tests; the server answers only through the overload that records who.</summary>
    internal void Respond(Guid id, bool approved, string? answer = null) => Answer(id, approved, answer);

    private PendingApproval? Answer(Guid id, bool approved, string? answer)
    {
        if (!_pending.TryRemove(id, out var req)) return null;
        req.SetAnswer(approved, answer);
        req.Tcs.TrySetResult(approved);
        PendingChanged?.Invoke();
        return req;
    }

    /// <summary>Denies everything a session is still waiting on — it was cancelled or its process is gone.</summary>
    public void CancelSession(string sessionId) => Drop(sessionId, record: true);

    /// <summary>
    /// Takes down a session's cards without deciding them: the connection to the process that asked is gone, but
    /// the process still waits and asks again when it's back. Nothing was denied, so nothing is audited.
    /// </summary>
    public void WithdrawSession(string sessionId) => Drop(sessionId, record: false);

    private void Drop(string sessionId, bool record)
    {
        var any = false;
        foreach (var (key, req) in _pending)
        {
            if (req.SessionId != sessionId || !_pending.TryRemove(key, out _)) continue;
            req.Tcs.TrySetResult(false);
            if (record)
                audit?.Record(AuditEvents.Approval, AuditEvents.Cancelled, AuditActor.System, sessionId,
                    $"{Describe(req)}: the session ended first", outcome: "denied", scope: Scope(req));
            any = true;
        }
        if (any) PendingChanged?.Invoke();
    }

    private void Record(PendingApproval req, AuditActor by, bool approved, string outcome, string? why)
    {
        var what = Describe(req) + (req.Answer is { } a ? $", and {a} from now on" : "") + (why is null ? "" : $" ({why})");
        audit?.Record(AuditEvents.Approval, approved ? AuditEvents.Approved : AuditEvents.Denied, by, req.SessionId, what,
            outcome, Scope(req));
    }

    private static string Describe(PendingApproval req) =>
        req.Source switch
        {
            ApprovalSource.Daemon => $"{req.Summary} on daemon {req.Origin}",
            ApprovalSource.Repl   => $"{req.Summary} in a chat",
            _                     => $"{req.Summary} in a session",
        };

    private static string Scope(PendingApproval req) => $"session:{req.SessionId}";
}
