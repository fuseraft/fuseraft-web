using System.Collections.Concurrent;
using fuseraft.Web.Models;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Crews;

/// <summary>Where a crew's triggers last ran: when, and what went wrong if anything did.</summary>
public sealed record CrewTick(DateTimeOffset At, string? Error);

/// <summary>
/// Runs fuseraft for shared crews: in each crew's own home, as its own account in the sandbox when the server has one,
/// with the crew's own model key and nobody else's. Members' homes, keys and sign-ins never reach a crew's bots.
/// </summary>
public sealed class CrewHost(CrewStore crews, FuseraftCli cli)
{
    private readonly ConcurrentDictionary<string, ModelProfileService> _profiles = new();
    private readonly ConcurrentDictionary<string, CrewTick> _ticks = new();

    internal bool UseKeychain { get; init; } = true;

    public CrewStore Store => crews;

    /// <summary>
    /// The account a crew's processes run as: not anyone's, with the crew's home, and its project as its only workspace,
    /// so the sandbox lets them write there and nowhere else.
    /// </summary>
    public WebUser Account(Crew crew) => new()
    {
        Id = $"crew-{crew.Id}", UserName = $"crew {crew.Name}", Home = crews.Home(crew.Id), WorkspaceRoots = [crew.Project],
    };

    /// <summary>The crew's one model profile; its key is in the keychain under the crew, not under any member.</summary>
    public ModelProfileService Profiles(string crewId) =>
        _profiles.GetOrAdd(crewId, id => new ModelProfileService(crews.Folder(id), $"crew-{id}/", UseKeychain));

    public async Task<ModelProfile?> ModelAsync(string crewId) => (await Profiles(crewId).ListAsync()).FirstOrDefault();

    /// <summary>fuseraft for this crew: its home, its sandbox, and its model's key.</summary>
    public async Task<FuseraftCli> CliAsync(Crew crew) =>
        cli.ForUser(Account(crew)).WithEnvironment(await Profiles(crew.Id).KeyEnvironmentAsync());

    /// <summary>The crew's bots, for <paramref name="user"/>, with what they may do checked by their role.</summary>
    public async Task<BotService> BotsAsync(Crew crew, Func<WebUser> user) =>
        new(await CliAsync(crew), WorkspaceAccess.For(Account(crew)), new CrewGate(crews, crew.Id, user));

    /// <summary>
    /// Makes <paramref name="profile"/> the model the crew's bots run on, and writes it into the crew home's settings, so a
    /// wake, which reads them, uses it. A blank key keeps the one saved.
    /// </summary>
    public async Task SetModelAsync(Crew crew, ModelProfile profile, string? apiKey)
    {
        var profiles = Profiles(crew.Id);
        foreach (var old in (await profiles.ListAsync()).Where(p => p.Id != profile.Id))
            await profiles.DeleteAsync(old.Id);
        await profiles.SaveAsync(profile, apiKey);

        var home = cli.ForHome(crews.Home(crew.Id));
        await home.RunAsync("settings", "set", "provider.modelId", profile.ModelId);
        await home.RunAsync("settings", "set", "provider.apiKeyEnvVar", profile.ApiKeyEnvVar);
        // Empty clears it, so a model from another provider doesn't keep the last one's endpoint.
        await home.RunAsync("settings", "set", "provider.endpoint", profile.Endpoint.Trim());
        await home.RunAsync("settings", "set", "provider.type", profile.Provider.Trim());
    }

    public CrewTick? LastTick(string crewId) => _ticks.GetValueOrDefault(crewId);

    internal void Ticked(string crewId, CrewTick tick) => _ticks[crewId] = tick;
}
