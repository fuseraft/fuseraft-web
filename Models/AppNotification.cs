namespace fuseraft.Web.Models;

public enum NotificationKind { Approval, Question, SessionFinished, SessionFailed, ChatReplied, ChatFailed, TaskFinished, TaskFailed, JobFinished, JobFailed, Test, AuditHead }

/// <summary>Something that happened in a user's sessions, chats, daemon tasks or scheduled jobs, for the browser to tell them about.</summary>
/// <param name="OwnerId">The account it belongs to; null means only admins see it.</param>
/// <param name="Link">The page that shows it.</param>
public sealed record AppNotification(NotificationKind Kind, string? OwnerId, string Title, string Body, string Link)
{
    public Guid           Id { get; init; } = Guid.NewGuid();
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
    /// <summary>False for an approval admins may answer too; everything else tells only its owner.</summary>
    public bool OwnerOnly { get; init; } = true;
    /// <summary>For an approval or question: whether it's still unanswered.</summary>
    public Func<bool>? StillWaiting { get; init; }
    /// <summary>Facts a machine reads, sent as <c>data</c> in a JSON webhook: an audit checkpoint's heads.</summary>
    public object? Data { get; init; }

    public bool IsFor(Services.Users.WebUser user) =>
        OwnerId is null ? user.IsAdmin : OwnerOnly ? OwnerId == user.Id : user.CanAccess(OwnerId);

    /// <summary>The group people turn on or off: <c>attention</c>, <c>results</c>, <c>replies</c>, or <c>audit</c> for admins' webhooks.</summary>
    public string Category => Kind switch
    {
        NotificationKind.Approval or NotificationKind.Question => "attention",
        NotificationKind.ChatReplied                           => "replies",
        NotificationKind.AuditHead                             => "audit",
        _                                                      => "results",
    };

    /// <summary><c>info</c>, <c>ok</c>, <c>warn</c> or <c>err</c>; the kind decides it unless it's set.</summary>
    public string Level
    {
        get => _level ?? DefaultLevel;
        init => _level = value;
    }
    private readonly string? _level;

    private string DefaultLevel => Kind switch
    {
        NotificationKind.Approval or NotificationKind.Question                                => "warn",
        NotificationKind.SessionFailed or NotificationKind.ChatFailed or NotificationKind.TaskFailed
            or NotificationKind.JobFailed                                                     => "err",
        NotificationKind.SessionFinished or NotificationKind.TaskFinished or NotificationKind.JobFinished => "ok",
        _                                                                                     => "info",
    };
}
