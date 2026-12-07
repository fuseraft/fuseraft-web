using System.Text.Json.Serialization;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Crews;

/// <summary>What a member of a shared crew may do; each role can do everything the one before it can.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CrewRole>))]
public enum CrewRole
{
    /// <summary>Sees the bots, their inbox, logs, notes and audit logs.</summary>
    Viewer,
    /// <summary>Also answers the inbox (approve once, deny, answer), wakes the bots and sends them messages.</summary>
    Operator,
    /// <summary>Also widens or changes the crew: approve always, enable, pause, new and removed bots, members and its model.</summary>
    Owner,
}

/// <summary>What an action on a crew's bots needs.</summary>
public enum CrewPermission { View, Answer, Wake, Manage }

public sealed class CrewMember
{
    public required string UserId { get; init; }
    public CrewRole Role { get; set; }
}

/// <summary>
/// A project whose bots this server runs for several people: with its own fuseraft home and model, so no member's
/// sign-ins or keys reach the others' work, and with each member's role deciding what they may do.
/// </summary>
public sealed class Crew
{
    public required string Id      { get; init; }
    public required string Name    { get; set; }
    /// <summary>The project directory its bots are in (<c>.fuseraft/bots/</c>).</summary>
    public required string Project { get; init; }
    public List<CrewMember> Members { get; init; } = [];
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;

    public CrewRole? RoleOf(string userId) => Members.FirstOrDefault(m => m.UserId == userId)?.Role;

    public Crew Copy() => new()
    {
        Id = Id, Name = Name, Project = Project, Created = Created,
        Members = [.. Members.Select(m => new CrewMember { UserId = m.UserId, Role = m.Role })],
    };

    public static bool Allows(CrewRole role, CrewPermission permission) => permission switch
    {
        CrewPermission.View   => true,
        CrewPermission.Answer => role >= CrewRole.Operator,
        CrewPermission.Wake   => role >= CrewRole.Operator,
        _                     => role == CrewRole.Owner,
    };

    /// <summary>
    /// Whether <paramref name="user"/>, holding <paramref name="role"/>, may answer an item whose ask rule names
    /// <paramref name="approvers"/> (user names or roles; none means any operator). A viewer never may.
    /// </summary>
    public static bool MayAnswer(WebUser user, CrewRole role, IReadOnlyList<string> approvers) =>
        Allows(role, CrewPermission.Answer) &&
        (approvers.Count == 0 || approvers.Any(a =>
            // A role's name is always the role, so an account called "owner" isn't one.
            a.Equals("owner", StringComparison.OrdinalIgnoreCase)    ? role == CrewRole.Owner
            : a.Equals("operator", StringComparison.OrdinalIgnoreCase) ? role >= CrewRole.Operator
            : a.Equals(user.UserName, StringComparison.OrdinalIgnoreCase)));
}
