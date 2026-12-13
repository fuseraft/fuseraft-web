using System.Text.Json;
using fuseraft.Web.Models;

namespace fuseraft.Web.Services;

/// <summary>
/// The last audit-log head this server saw intact for each bot, kept in its own data folder. Checking a log against it
/// (<c>--expect</c>, <c>?expect=</c>) catches a log cut short or rewritten from the start, which the chain alone can't:
/// this record is somewhere the bot never runs.
/// </summary>
public sealed class AuditWitness(string path)
{
    private readonly Lock _lock = new();

    /// <summary>The key for a bot in a workspace on this server.</summary>
    public static string Local(string workspace, string bot) => $"local\n{Path.GetFullPath(workspace)}\n{bot}";

    /// <summary>The key for a bot of a shared crew, whose log is in the crew's home rather than anyone's.</summary>
    public static string Crew(string crewId, string bot) => $"crew\n{crewId}\n{bot}";

    /// <summary>The key for a bot on a daemon.</summary>
    public static string Remote(Guid daemon, string bot) => $"daemon\n{daemon}\n{bot}";

    /// <summary>
    /// The key for a bot's log on this server by where the file is, which tells two people's bots of the same name in the
    /// same project apart, unlike <see cref="Local"/>.
    /// </summary>
    public static string LogFile(string logPath) => $"file\n{Path.GetFullPath(logPath)}";

    public string? Head(string key)
    {
        lock (_lock) return Load().GetValueOrDefault(key);
    }

    /// <summary>
    /// The head for <paramref name="key"/>, or else one kept under a key this server used before (<see cref="Local"/>,
    /// <see cref="Crew"/>), so a log seen before a server update is still checked against what was seen.
    /// </summary>
    public string? Head(string key, Func<string, bool> legacy)
    {
        lock (_lock)
        {
            var heads = Load();
            return heads.GetValueOrDefault(key) ?? heads.Where(h => legacy(h.Key)).Select(h => h.Value).FirstOrDefault();
        }
    }

    /// <summary>Whether <paramref name="key"/> is an old <see cref="Local"/> key for a bot in a project whose folder is <paramref name="slug"/>.</summary>
    public static bool IsLocal(string key, string slug, string bot) =>
        key.Split('\n') is ["local", var workspace, var name] && name == bot && Audit.AuditFiles.ProjectSlug(workspace) == slug;

    /// <summary>Records the head of a log that checked out, so the next check can expect it.</summary>
    public void Saw(string key, WireBotAuditCheck check)
    {
        if (!check.Intact || check.Head is null) return;
        lock (_lock)
        {
            var heads = Load();
            if (heads.GetValueOrDefault(key) == check.Head) return;
            heads[key] = check.Head;
            Save(heads);
        }
    }

    /// <summary>Forgets a bot's head, for a log a person has looked at and accepts, such as a bot removed and made again.</summary>
    public void Forget(string key)
    {
        lock (_lock)
        {
            var heads = Load();
            if (heads.Remove(key)) Save(heads);
        }
    }

    private void Save(Dictionary<string, string> heads)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(heads));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(tmp, path, overwrite: true);
    }

    private Dictionary<string, string> Load()
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [] : []; }
        catch (JsonException) { return []; }
    }
}
