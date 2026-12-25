using fuseraft.Web.Models;
using fuseraft.Web.Services.Cli;

namespace fuseraft.Web.Services;

/// <summary>The model fuseraft itself is set up with (<c>provider.*</c> in its settings), as a profile's connection.</summary>
public sealed record CliModel(string Provider, string ModelId, string Endpoint, string? KeyEnvVar)
{
    /// <summary>Whether <paramref name="profile"/> already connects to this model.</summary>
    public bool SameAs(ModelProfile profile) =>
        string.Equals(profile.ModelId.Trim(), ModelId, StringComparison.OrdinalIgnoreCase)
        && string.Equals(profile.Endpoint.Trim().TrimEnd('/'), Endpoint.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Reads the account's fuseraft model and key, so the Profiles page can turn them into a profile.</summary>
public sealed class CliModelImport(FuseraftCli cli)
{
    /// <summary>The model in the account's fuseraft settings, or null when none is set or fuseraft can't be asked.</summary>
    public async Task<CliModel?> ReadAsync()
    {
        List<WireSetting> settings;
        try { settings = await cli.ListAsync<WireSetting>("settings", "show", "--json"); }
        catch (FuseraftCliException) { return null; }
        string Get(string key) => settings.FirstOrDefault(s => s.Key == key)?.Value?.Trim() ?? "";
        return From(Get("provider.type"), Get("provider.modelId"), Get("provider.endpoint"), Get("provider.apiKeyEnvVar"));
    }

    internal static CliModel? From(string type, string modelId, string endpoint, string keyEnvVar) =>
        string.IsNullOrWhiteSpace(modelId)
            ? null
            : new(type.Trim().ToLowerInvariant(), modelId.Trim(), endpoint.Trim(), string.IsNullOrWhiteSpace(keyEnvVar) ? null : keyEnvVar.Trim());

    /// <summary>
    /// fuseraft's key for <paramref name="model"/>: the one in its keychain, else the variable its settings name, read
    /// only when this account's commands get the server's environment anyway. Null when neither is there.
    /// </summary>
    public async Task<string?> KeyAsync(CliModel model, Func<string, string?>? environment = null)
    {
        if (await cli.StoredKeyAsync() is { } stored) return stored;
        if (model.KeyEnvVar is { } name && cli.SharesServerEnvironment
            && (environment ?? Environment.GetEnvironmentVariable)(name) is { Length: > 0 } value)
            return value.Trim();
        return null;
    }
}
