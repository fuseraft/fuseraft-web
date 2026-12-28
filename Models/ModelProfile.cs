using System.Text.Json.Serialization;

namespace fuseraft.Web.Models;

public sealed record ModelProfile
{
    public string Id       { get; init; } = string.Empty;
    public string Name     { get; init; } = string.Empty;
    public string ModelId  { get; init; } = string.Empty;
    public string Endpoint { get; init; } = string.Empty;
    public string Provider { get; init; } = string.Empty;

    public string? ReasoningEffort { get; init; }

    [JsonIgnore]
    public string ApiKeyEnvVar => $"FUSERAFT_PROFILE_{Id}_KEY";

    /// <summary>
    /// The variable the provider's own tools read the key from (<c>ANTHROPIC_API_KEY</c>, …), so a team that names no
    /// <c>apiKeyEnvVar</c> and an outside agent such as Claude Code find it. Null unless the profile talks to that provider's
    /// own API: a key for a gateway or another server must not reach a variable that sends it to the vendor.
    /// </summary>
    [JsonIgnore]
    public string? ProviderKeyEnvVar =>
        ProviderKeys.TryGetValue(Provider ?? "", out var p) && (string.IsNullOrWhiteSpace(Endpoint) || HostOf(Endpoint) == p.Host)
            ? p.EnvVar : null;

    private static readonly Dictionary<string, (string EnvVar, string Host)> ProviderKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["anthropic"] = ("ANTHROPIC_API_KEY", "api.anthropic.com"),
        ["openai"]    = ("OPENAI_API_KEY", "api.openai.com"),
        ["xai"]       = ("XAI_API_KEY", "api.x.ai"),
        ["google"]    = ("GOOGLE_AI_API_KEY", "generativelanguage.googleapis.com"),
        ["mistral"]   = ("MISTRAL_API_KEY", "api.mistral.ai"),
    };

    private static string? HostOf(string endpoint) =>
        Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri.Host.ToLowerInvariant() : null;
}
