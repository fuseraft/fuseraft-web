using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using fuseraft.Web.Models;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Crews;

/// <summary>Where a crew's triggers last ran: when, and what went wrong if anything did.</summary>
public sealed record CrewTick(DateTimeOffset At, string? Error);

/// <summary>
/// Runs fuseraft for shared crews: in each crew's own home, as its own account in the sandbox when the server has one,
/// with the crew's own model key and nobody else's. Members' homes, keys and sign-ins never reach a crew's bots.
/// </summary>
public sealed class CrewHost(CrewStore crews, FuseraftCli cli, IOptions<WebOptions>? web = null, Sandbox.Sandbox? sandbox = null)
{
    private readonly ConcurrentDictionary<string, ModelProfileService> _profiles = new();
    private readonly ConcurrentDictionary<string, CrewTick> _ticks = new();

    internal bool UseKeychain { get; init; } = true;

    public CrewStore Store => crews;

    public bool Sandboxed => sandbox?.Enabled == true;

    /// <summary>Why this server won't run crews' bots, or null when it will.</summary>
    public string? Refusal =>
        Sandboxed || web?.Value.UnsandboxedCrews == true
            ? null
            : "This server runs shared crews' bots only in the sandbox, and it's off. Turn on Fuseraft:Sandbox:Enabled, " +
              "or set Fuseraft:UnsandboxedCrews if everyone who can wake a crew's bots may use this server's account.";

    private readonly TimeSpan? _tickLimit;

    /// <summary>The longest one crew's <c>bot tick</c> may run (<c>Fuseraft:CrewTickMinutes</c>).</summary>
    public TimeSpan TickLimit
    {
        get => _tickLimit ?? TimeSpan.FromMinutes(Math.Max(1, web?.Value.CrewTickMinutes ?? 120));
        internal init => _tickLimit = value;
    }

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

    /// <summary>
    /// fuseraft for this crew: its home, its sandbox, its model's key, and nothing of the server's own environment.
    /// Throws when the server won't run crews (<see cref="Refusal"/>).
    /// </summary>
    public async Task<FuseraftCli> CliAsync(Crew crew)
    {
        if (Refusal is { } refusal) throw new FuseraftCliException(refusal);
        return cli.ForUser(Account(crew)).WithEnvironment(await Profiles(crew.Id).KeyEnvironmentAsync(), isolated: true);
    }

    /// <summary>The crew's bots, for <paramref name="user"/>, with what they may do checked by their role.</summary>
    public async Task<BotService> BotsAsync(Crew crew, Func<WebUser> user, Func<AuditActor>? actor = null) =>
        new(await CliAsync(crew), WorkspaceAccess.For(Account(crew)), new CrewGate(crews, crew.Id, user, actor));

    /// <summary>
    /// Makes <paramref name="profile"/> the model the crew's bots run on, and writes it into the crew home's settings, so a
    /// wake, which reads them, uses it. A blank key keeps the one saved.
    /// </summary>
    public async Task SetModelAsync(Crew crew, ModelProfile profile, string? apiKey)
    {
        var profiles = Profiles(crew.Id);
        foreach (var old in (await profiles.ListAsync()).Where(p => p.Id != profile.Id))
            await profiles.DeleteAsync(old.Id, AuditActor.System);
        await profiles.SaveAsync(profile, apiKey, AuditActor.System);

        var home = cli.ForHome(crews.Home(crew.Id));
        await home.RunAsync("settings", "set", "provider.modelId", profile.ModelId);
        await home.RunAsync("settings", "set", "provider.apiKeyEnvVar", profile.ApiKeyEnvVar);
        // Empty clears it, so a model from another provider doesn't keep the last one's endpoint.
        await home.RunAsync("settings", "set", "provider.endpoint", profile.Endpoint.Trim());
        await home.RunAsync("settings", "set", "provider.type", profile.Provider.Trim());
    }

    /// <summary>Forgets a removed crew's model key, from the keychain too, and what this server remembers of it.</summary>
    public async Task ForgetAsync(string crewId)
    {
        var profiles = Profiles(crewId);
        foreach (var p in await profiles.ListAsync()) await profiles.DeleteAsync(p.Id, AuditActor.System);
        _profiles.TryRemove(crewId, out _);
        _ticks.TryRemove(crewId, out _);
    }

    public CrewTick? LastTick(string crewId) => _ticks.GetValueOrDefault(crewId);

    internal void Ticked(string crewId, CrewTick tick) => _ticks[crewId] = tick;
}
