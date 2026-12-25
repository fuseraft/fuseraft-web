using System.Text;

namespace fuseraft.Web.Services.Audit;

/// <summary>Reading audit logs on disk: the server's, and the bots' the CLI writes under a fuseraft home.</summary>
public static class AuditFiles
{
    /// <summary>The lines of a JSONL file, last first, read from the end in blocks so the newest cost only what they take.</summary>
    public static IEnumerable<string> LinesBackwards(string path)
    {
        if (!File.Exists(path)) yield break;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer   = new byte[64 * 1024];
        var pending  = new List<byte[]>();
        var position = stream.Length;
        while (position > 0)
        {
            var size = (int)Math.Min(buffer.Length, position);
            position -= size;
            stream.Position = position;
            stream.ReadExactly(buffer, 0, size);
            var end = size;
            for (var i = size - 1; i >= 0; i--)
            {
                if (buffer[i] != (byte)'\n') continue;
                pending.Insert(0, buffer[(i + 1)..end]);
                if (Line(pending) is { } line) yield return line;
                pending.Clear();
                end = i;
            }
            pending.Insert(0, buffer[..end]);
        }
        if (Line(pending) is { } first) yield return first;

        static string? Line(List<byte[]> parts)
        {
            var text = Encoding.UTF8.GetString([.. parts.SelectMany(p => p)]).TrimEnd('\r');
            return text.Length == 0 ? null : text;
        }
    }

    /// <summary>An audit line's <c>seq</c>, or null for a line that isn't one.</summary>
    public static long? SeqOf(string line)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(line);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("seq", out var seq) && seq.TryGetInt64(out var n) ? n : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>The lines of a JSONL file, oldest first, skipping blank ones.</summary>
    public static IEnumerable<string> Lines(string path)
    {
        if (!File.Exists(path)) yield break;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
            if (line.Length > 0) yield return line;
    }

    /// <summary>
    /// The folder the CLI names after a project under <c>&lt;home&gt;/bots/</c>: the CLI's <c>FuseraftPaths.ProjectSlug</c>,
    /// which must stay the same as it.
    /// </summary>
    public static string ProjectSlug(string projectRoot)
    {
        var path = Path.GetFullPath(projectRoot);
        if (path.Length >= 2 && path[1] == ':') path = path[2..];
        return path.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Replace(Path.DirectorySeparatorChar, '-')
            .Replace(Path.AltDirectorySeparatorChar, '-')
            .ToLowerInvariant();
    }

    /// <summary>Where the CLI keeps a bot's audit log, for a fuseraft home and the project the bot is in.</summary>
    public static string BotLog(string home, string projectRoot, string bot) =>
        Path.Combine(home, "bots", ProjectSlug(projectRoot), bot, "audit.jsonl");

    /// <summary>
    /// The name of the project a bot folder is for, from the <c>project.json</c> the CLI (v1.55.1 and later) writes
    /// beside its bots; null for a folder an older CLI made.
    /// </summary>
    public static string? ProjectName(string home, string slug)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(home, "bots", slug, "project.json")));
            return doc.RootElement.TryGetProperty("path", out var p) && p.GetString() is { Length: > 0 } path
                && Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Every bot audit log under a fuseraft home: (project folder name, bot, path).</summary>
    public static IEnumerable<(string Slug, string Bot, string Path)> BotLogs(string home)
    {
        var bots = Path.Combine(home, "bots");
        if (!Directory.Exists(bots)) yield break;
        foreach (var project in SafeDirs(bots))
            foreach (var bot in SafeDirs(project))
            {
                var log = Path.Combine(bot, "audit.jsonl");
                if (File.Exists(log)) yield return (Path.GetFileName(project), Path.GetFileName(bot), log);
            }
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir).Order(StringComparer.Ordinal).ToArray(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
