using fuseraft.Web.Models;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Crews;

/// <summary>A crew as one person sees it: with their role, or none for an admin who isn't a member.</summary>
public sealed record CrewView(Crew Crew, CrewRole? Role)
{
    public bool IsMember => Role is not null;
}

/// <summary>
/// The shared crews for the signed-in person. Admins create and remove crews and may manage any crew's members, to
/// set one up or recover it, but only members act on its bots. An owner manages their crew's members and model.
/// </summary>
public sealed class CrewService(CrewHost host, CurrentUser current, UserStore users)
{
    private CrewStore Store => host.Store;

    private WebUser Me => current.User;

    /// <summary>The crews this person is in; an admin sees every crew.</summary>
    public IReadOnlyList<CrewView> Visible()
    {
        var me = Me;
        return [.. Store.All()
            .Where(c => me.IsAdmin || c.RoleOf(me.Id) is not null)
            .Select(c => new CrewView(c, c.RoleOf(me.Id)))
            .OrderBy(v => v.Crew.Name, StringComparer.OrdinalIgnoreCase)];
    }

    public CrewView? Find(string? id) => Visible().FirstOrDefault(v => v.Crew.Id == id);

    /// <summary>The crew's bots, as this person may use them; throws unless they're a member.</summary>
    public Task<BotService> BotsAsync(string crewId)
    {
        var crew = Store.Find(crewId) ?? throw new UnauthorizedAccessException("That crew no longer exists.");
        if (crew.RoleOf(Me.Id) is null) throw new UnauthorizedAccessException($"You're not a member of {crew.Name}.");
        return host.BotsAsync(crew, () => current.User);
    }

    public Crew Create(string name, string project)
    {
        RequireAdmin();
        return Store.Create(name, project, Me.Id);
    }

    public void Delete(string crewId)
    {
        RequireAdmin();
        Store.Delete(crewId);
    }

    /// <summary>Adds a member by user name, or changes their role.</summary>
    public void SetMember(string crewId, string userName, CrewRole role)
    {
        RequireManager(crewId);
        var user = users.FindByName(userName.Trim()) ?? throw new ArgumentException($"There's no account named '{userName.Trim()}'.");
        if (user.Disabled) throw new ArgumentException($"{user.UserName}'s account is disabled.");
        Store.SetMember(crewId, user.Id, role);
    }

    public void RemoveMember(string crewId, string userId)
    {
        RequireManager(crewId);
        Store.RemoveMember(crewId, userId);
    }

    /// <summary>The members, with their accounts; an account deleted since is left out.</summary>
    public IReadOnlyList<(WebUser User, CrewRole Role)> Members(string crewId) =>
        [.. (Store.Find(crewId)?.Members ?? [])
            .Select(m => (User: users.Find(m.UserId), m.Role))
            .Where(m => m.User is not null)
            .Select(m => (m.User!, m.Role))];

    public bool CanManage(string crewId) => Me.IsAdmin || Store.Find(crewId)?.RoleOf(Me.Id) == CrewRole.Owner;

    public Task<ModelProfile?> ModelAsync(string crewId) => host.ModelAsync(crewId);

    public Task<bool> HasKeyAsync(string crewId, string profileId) => host.Profiles(crewId).HasKeyAsync(profileId);

    public async Task SetModelAsync(string crewId, ModelProfile profile, string? apiKey)
    {
        RequireManager(crewId);
        var crew = Store.Find(crewId) ?? throw new KeyNotFoundException("No such crew.");
        if (string.IsNullOrWhiteSpace(profile.ModelId)) throw new ArgumentException("A model ID is required.");
        // A saved key goes only where it was entered for: a new endpoint or provider needs it entered again.
        var saved = await host.ModelAsync(crewId);
        if (string.IsNullOrWhiteSpace(apiKey) && saved is not null &&
            (!string.Equals(saved.Endpoint.Trim(), profile.Endpoint.Trim(), StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(saved.Provider.Trim(), profile.Provider.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Enter the API key again for a new endpoint or provider, so the saved key isn't sent somewhere it wasn't meant for.");
        await host.SetModelAsync(crew, profile with { Id = saved?.Id ?? profile.Id }, apiKey);
    }

    public CrewTick? LastTick(string crewId) => host.LastTick(crewId);

    private void RequireAdmin()
    {
        if (!Me.IsAdmin) throw new UnauthorizedAccessException("Only an admin can create or remove a crew.");
    }

    private void RequireManager(string crewId)
    {
        if (!CanManage(crewId)) throw new UnauthorizedAccessException("Only the crew's owners, or an admin, can change its members and model.");
    }
}
