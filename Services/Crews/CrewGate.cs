using fuseraft.Web.Models;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Crews;

/// <summary>
/// What one person may do with a shared crew's bots, checked by <see cref="BotService"/> on the server before each command,
/// whatever the page shows. The role is read again every time, so a member removed or demoted is refused at once.
/// </summary>
/// <param name="actor">Who the server's audit log names, with their address; the person without one when not given.</param>
public sealed class CrewGate(CrewStore crews, string crewId, Func<WebUser> user, Func<AuditActor>? actor = null)
{
    public string CrewId => crewId;

    public WebUser User => user();

    /// <summary>Who the audit log names: the person, and that it came through this server.</summary>
    public string By => $"{User.UserName} (fuseraft-web)";

    /// <summary>The person's role now; throws when they're no longer a member, or the crew is gone.</summary>
    public CrewRole Role
    {
        get
        {
            var me   = User;
            var crew = crews.Find(crewId) ?? throw new UnauthorizedAccessException("That crew no longer exists.");
            return crew.RoleOf(me.Id) ?? throw new UnauthorizedAccessException($"You're not a member of {crew.Name}.");
        }
    }

    public bool Can(CrewPermission permission)
    {
        try { return Crew.Allows(Role, permission); }
        catch (UnauthorizedAccessException) { return false; }
    }

    public void Require(CrewPermission permission)
    {
        var role = Role;
        if (!Crew.Allows(role, permission))
            throw new UnauthorizedAccessException(permission switch
            {
                CrewPermission.Answer or CrewPermission.Wake => $"A {Name(role)} can't do that: it takes an operator or an owner of the crew.",
                _                                            => $"A {Name(role)} can't do that: it takes an owner of the crew.",
            });
    }

    public bool MayAnswer(WireBotInboxItem item)
    {
        try { return Crew.MayAnswer(User, Role, item.Approvers); }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Throws unless the person may answer <paramref name="item"/>, as its bot file's <c>approvers</c> say now.</summary>
    public void RequireAnswer(WireBotInboxItem item)
    {
        Require(CrewPermission.Answer);
        if (!Crew.MayAnswer(User, Role, item.Approvers))
            throw new UnauthorizedAccessException(
                $"Only {string.Join(", ", item.Approvers)} may answer this: the bot file's approvers say so for this rule.");
    }

    /// <summary>Notes a change to the crew's bots that fuseraft's own audit log doesn't name a person for.</summary>
    public void Record(string evt, string change) => crews.Record(crewId, actor?.Invoke() ?? AuditActor.Of(User, "web"), evt, change);

    private static string Name(CrewRole role) => role.ToString().ToLowerInvariant();
}
