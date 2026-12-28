using fuseraft.Web.Models;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services;

/// <summary>Team files, listed and validated by the fuseraft CLI.</summary>
public sealed class ConfigService(FuseraftCli cli, WorkspaceAccess access, ModelProfileService? profiles = null)
{
    public Task<List<WireConfigSummary>> ListConfigsAsync(string directory) =>
        cli.ListAsync<WireConfigSummary>("config", "--list", "--dir", access.Check(directory), "--json");

    /// <summary>Validates with the keys a session gets, so a team that reads a profile's key isn't told it's missing.</summary>
    public async Task<WireValidation> ValidateAsync(string path)
    {
        var checkedPath = access.Check(path);
        var withKeys = profiles is null ? cli : cli.WithEnvironment(await profiles.KeyEnvironmentAsync());
        return await withKeys.ItemAsync<WireValidation>("validate", checkedPath, "--json");
    }
}
