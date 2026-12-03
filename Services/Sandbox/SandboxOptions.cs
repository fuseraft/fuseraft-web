namespace fuseraft.Web.Services.Sandbox;

/// <summary>The <c>Fuseraft:Sandbox</c> section: running non-admins' fuseraft processes in bubblewrap, for a public server.</summary>
public sealed class SandboxOptions
{
    /// <summary>Run every process a non-admin starts in a sandbox that sees only their own files and reaches only allowed hosts.</summary>
    public bool Enabled { get; set; }

    /// <summary>The bubblewrap executable: a path, or a name resolved on PATH.</summary>
    public string Bwrap { get; set; } = "bwrap";

    /// <summary>socat, which carries a sandbox's HTTPS proxy connections out to the server.</summary>
    public string Socat { get; set; } = "socat";

    /// <summary>Hosts agents may reach over HTTPS besides <see cref="DefaultHosts"/>: <c>example.com</c>, or <c>*.example.com</c> for its subdomains.</summary>
    public List<string> AllowedHosts { get; set; } = [];

    /// <summary>Whether <see cref="DefaultHosts"/> (the model providers and git hosts) are allowed.</summary>
    public bool UseDefaultHosts { get; set; } = true;

    /// <summary>The largest file a sandboxed process may write, in megabytes, so one account can't fill the disk with one file.</summary>
    public int MaxFileSizeMb { get; set; } = 1024;

    /// <summary>How many chats and sessions one non-admin may have running at once.</summary>
    public int MaxRunning { get; set; } = 2;

    /// <summary>The model providers fuseraft knows and the public git hosts.</summary>
    public static IReadOnlyList<string> DefaultHosts { get; } =
    [
        "api.anthropic.com", "api.openai.com", "api.x.ai", "generativelanguage.googleapis.com", "api.mistral.ai",
        "api.deepseek.com", "api.groq.com", "api.together.xyz", "openrouter.ai",
        "github.com", "codeload.github.com", "objects.githubusercontent.com", "raw.githubusercontent.com",
        "gitlab.com", "bitbucket.org",
    ];

    public IEnumerable<string> Hosts => UseDefaultHosts ? DefaultHosts.Concat(AllowedHosts) : AllowedHosts;

    public bool IsAllowedHost(string host)
    {
        host = host.Trim().TrimEnd('.');
        foreach (var pattern in Hosts.Select(h => h.Trim().TrimEnd('.')).Where(h => h.Length > 0))
        {
            if (pattern.StartsWith("*."))
            {
                if (host.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase) && host.Length > pattern.Length - 1)
                    return true;
            }
            else if (host.Equals(pattern, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
