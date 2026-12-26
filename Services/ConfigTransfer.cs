using System.Text.Json;
using System.Text.Json.Serialization;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Themes;
using fuseraft.Web.Services.Users;
using fuseraft.Web.Services.Mcp;

namespace fuseraft.Web.Services;

/// <summary>
/// The server's configuration as a file, for setting up another server like this one or keeping it in version control:
/// MCP servers, the audit settings an admin can change and the CLI version in use. It holds no accounts and no secrets:
/// an MCP server's token stays behind, and a file says only that one was set.
/// </summary>
public sealed class ConfigDocument
{
    public const string FormatName = "fuseraft-command-config";
    public const int CurrentVersion = 1;

    public string Format { get; init; } = FormatName;
    public int Version { get; init; } = CurrentVersion;
    public string? Product { get; init; }
    public string? WebVersion { get; init; }
    public DateTimeOffset ExportedAt { get; init; }
    public string? ExportedBy { get; init; }
    public List<McpEntry> McpServers { get; init; } = [];
    public AuditEntry? Audit { get; init; }
    /// <summary>The CLI version in use; null means the one the server was installed with.</summary>
    public string? Cli { get; init; }
    /// <summary>The themes shared with everyone; themes kept to one account aren't exported.</summary>
    public List<ThemeEntry>? Themes { get; init; }
    /// <summary>The shared theme, by name, that accounts which haven't picked one use; null for the built-in look.</summary>
    public string? DefaultTheme { get; init; }

    public sealed record ThemeEntry(string Name, string Base, Dictionary<string, string> Colors, string? Author);

    public sealed record McpEntry(string Name, string Url, bool Enabled, bool HadToken);

    public sealed record AuditEntry(bool RecordAddresses, int RotateMb, int CheckpointMinutes, string? CheckpointEmail,
        int CheckpointEmailMinutes, string? Forward);
}

/// <summary>One change an import would make, or why it won't.</summary>
public sealed record ConfigChange(string Area, string What, bool Applies, string? Note = null);

/// <summary>Exports <see cref="ConfigDocument"/>s and applies them: by name, adding and changing, never deleting.</summary>
public sealed class ConfigTransfer(McpServerStore mcp, AuditConfig auditConfig, ManagedCli cli, ServerAudit audit, ThemeStore themes)
{
    public const long MaxBytes = 1024 * 1024;

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Export(AuditActor by)
    {
        var a = auditConfig.Current;
        var doc = new ConfigDocument
        {
            Product = "fuseraft Command",
            WebVersion = SystemInfo.WebVersion,
            ExportedAt = DateTimeOffset.UtcNow,
            ExportedBy = by.Name,
            McpServers = [.. mcp.All().Select(s => new ConfigDocument.McpEntry(s.Name, s.Url, s.Enabled, s.HasToken))],
            Audit = new(a.RecordAddresses, a.RotateMb, a.CheckpointMinutes, a.CheckpointEmail, a.CheckpointEmailMinutes, a.Forward),
            Cli = cli.Active?.ToString(),
            Themes = [.. themes.SharedThemes().Select(t => new ConfigDocument.ThemeEntry(t.Name, t.Base, Themes.Themes.Complete(t.Colors, t.Base), t.Author))],
            DefaultTheme = themes.Default?.Name,
        };
        audit.Record(AuditEvents.System, AuditEvents.ConfigExported, by, "configuration",
            $"{doc.McpServers.Count} MCP server(s), audit settings, CLI {doc.Cli ?? "bundled"}, {doc.Themes.Count} shared theme(s)");
        return JsonSerializer.Serialize(doc, Json);
    }

    /// <summary>Reads a file an admin uploaded; throws <see cref="ConfigImportException"/> saying what's wrong with it.</summary>
    public static ConfigDocument Read(string json)
    {
        ConfigDocument? doc;
        try { doc = JsonSerializer.Deserialize<ConfigDocument>(json, Json); }
        catch (JsonException ex) { throw new ConfigImportException($"That isn't a configuration file: {ex.Message}"); }
        if (doc is null || doc.Format != ConfigDocument.FormatName)
            throw new ConfigImportException("That isn't a fuseraft Command configuration file.");
        if (doc.Version > ConfigDocument.CurrentVersion)
            throw new ConfigImportException($"That file was made by a newer fuseraft Command ({doc.WebVersion ?? "unknown"}). Upgrade this server first.");
        return doc;
    }

    /// <summary>What importing <paramref name="doc"/> would do, without doing it.</summary>
    public IReadOnlyList<ConfigChange> Plan(ConfigDocument doc) => Apply(doc, by: null);

    /// <summary>Imports <paramref name="doc"/> and returns what it did.</summary>
    public IReadOnlyList<ConfigChange> Import(ConfigDocument doc, AuditActor by)
    {
        var done = Apply(doc, by);
        audit.Record(AuditEvents.System, AuditEvents.ConfigImported, by, "configuration",
            $"{done.Count(c => c.Applies)} change(s) from a file exported {doc.ExportedAt:yyyy-MM-dd} by {doc.ExportedBy ?? "someone"}");
        return done;
    }

    /// <summary>Plans, or with <paramref name="by"/> applies, each part; one part failing doesn't stop the rest.</summary>
    private List<ConfigChange> Apply(ConfigDocument doc, AuditActor? by)
    {
        var changes = new List<ConfigChange>();
        McpServers(doc, by, changes);
        AuditSettings(doc, by, changes);
        CliVersion(doc, by, changes);
        SharedThemes(doc, by, changes);
        return changes;
    }

    private void SharedThemes(ConfigDocument doc, AuditActor? by, List<ConfigChange> changes)
    {
        foreach (var e in doc.Themes ?? [])
        {
            try
            {
                var name = Themes.Themes.CleanName(e.Name);
                var scheme = e.Base == ColorSchemes.Dark ? ColorSchemes.Dark : ColorSchemes.Light;
                var colors = Themes.Themes.Complete(e.Colors, scheme);
                var existing = themes.SharedThemes().FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.CurrentCultureIgnoreCase));
                if (existing is not null && existing.Base == scheme && Themes.Themes.Complete(existing.Colors, existing.Base).OrderBy(c => c.Key)
                        .SequenceEqual(colors.OrderBy(c => c.Key)))
                {
                    changes.Add(new("Theme", $"{name} is already shared this way", false));
                    continue;
                }
                if (by is not null) themes.ImportShared(name, scheme, colors, e.Author, by);
                changes.Add(new("Theme", existing is null ? $"Share {name} ({scheme})" : $"Change the colours of {name}", true));
            }
            catch (ThemeException ex) { changes.Add(new("Theme", e.Name, false, ex.Message)); }
        }
        if (doc.Themes is null) return;
        var current = themes.Default?.Name;
        if (string.Equals(current, doc.DefaultTheme, StringComparison.CurrentCultureIgnoreCase)) return;
        if (doc.DefaultTheme is null)
        {
            changes.Add(new("Default theme", $"{current} → the built-in look", true));
            if (by is not null) themes.ImportDefault(null, by);
            return;
        }
        var target = themes.SharedThemes().FirstOrDefault(t => string.Equals(t.Name, doc.DefaultTheme, StringComparison.CurrentCultureIgnoreCase));
        var coming = doc.Themes.Any(t => string.Equals(t.Name, doc.DefaultTheme, StringComparison.CurrentCultureIgnoreCase));
        if (target is null && !(coming && by is null))
        {
            changes.Add(new("Default theme", doc.DefaultTheme, false, "No shared theme has that name."));
            return;
        }
        changes.Add(new("Default theme", $"{current ?? "the built-in look"} → {doc.DefaultTheme}", true));
        if (by is not null && target is not null) themes.ImportDefault(target.Id, by);
    }

    private void McpServers(ConfigDocument doc, AuditActor? by, List<ConfigChange> changes)
    {
        foreach (var e in doc.McpServers)
        {
            var existing = mcp.All().FirstOrDefault(s => string.Equals(s.Name, e.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            try
            {
                if (existing is null)
                {
                    var note = e.HadToken ? "Add its token on the MCP page: tokens aren't exported." : null;
                    if (by is not null)
                    {
                        var added = mcp.Add(e.Name, e.Url, token: null, by);
                        if (!e.Enabled) mcp.SetEnabled(added.Id, false, by);
                    }
                    changes.Add(new("MCP server", $"Add {e.Name} ({McpServerStore.Host(e.Url)})", true, note));
                    continue;
                }
                var urlChanged = existing.Url != e.Url.Trim();
                if (!urlChanged && existing.Enabled == e.Enabled)
                {
                    changes.Add(new("MCP server", $"{e.Name} is already set up this way", false));
                    continue;
                }
                // A token is for the address it was given for: a file that moves the server mustn't send it elsewhere.
                var dropsToken = urlChanged && existing.HasToken;
                if (by is not null)
                {
                    if (urlChanged) mcp.Update(existing.Id, e.Url, dropsToken ? "" : null, by);
                    if (existing.Enabled != e.Enabled) mcp.SetEnabled(existing.Id, e.Enabled, by);
                }
                var what = new List<string>();
                if (urlChanged) what.Add($"address to {McpServerStore.Host(e.Url)}");
                if (existing.Enabled != e.Enabled) what.Add(e.Enabled ? "turn on" : "turn off");
                changes.Add(new("MCP server", $"Change {e.Name}: {string.Join(", ", what)}", true,
                    dropsToken ? "Its token is removed, since it was for the old address. Add it again on the MCP page." : null));
            }
            catch (ArgumentException ex)
            {
                changes.Add(new("MCP server", $"{e.Name}", false, ex.Message));
            }
        }
    }

    private void AuditSettings(ConfigDocument doc, AuditActor? by, List<ConfigChange> changes)
    {
        if (doc.Audit is not { } a) return;
        var current = auditConfig.Current;
        var wanted = new (string Name, object? Now, object? Then)[]
        {
            ("RecordAddresses", current.RecordAddresses, a.RecordAddresses),
            ("RotateMb", current.RotateMb, a.RotateMb),
            ("CheckpointMinutes", current.CheckpointMinutes, a.CheckpointMinutes),
            ("CheckpointEmail", Blank(current.CheckpointEmail), Blank(a.CheckpointEmail)),
            ("CheckpointEmailMinutes", current.CheckpointEmailMinutes, a.CheckpointEmailMinutes),
            ("Forward", Blank(current.Forward), Blank(a.Forward)),
        };
        var apply = new List<string>();
        foreach (var (name, now, then) in wanted)
        {
            if (Equals(now, then)) continue;
            if (auditConfig.IsLocked(name))
            {
                changes.Add(new("Audit setting", $"{Capital(AuditConfig.Label(name))}: {then ?? "none"}", false,
                    $"Set in this server's configuration (Fuseraft:Audit:{name}), so it stays {now ?? "none"}."));
                continue;
            }
            apply.Add(name);
            changes.Add(new("Audit setting", $"{Capital(AuditConfig.Label(name))}: {now ?? "none"} → {then ?? "none"}", true));
        }
        if (by is null || apply.Count == 0) return;
        var problem = auditConfig.Update(o =>
        {
            if (apply.Contains("RecordAddresses")) o.RecordAddresses = a.RecordAddresses;
            if (apply.Contains("RotateMb")) o.RotateMb = a.RotateMb;
            if (apply.Contains("CheckpointMinutes")) o.CheckpointMinutes = a.CheckpointMinutes;
            if (apply.Contains("CheckpointEmail")) o.CheckpointEmail = Blank(a.CheckpointEmail);
            if (apply.Contains("CheckpointEmailMinutes")) o.CheckpointEmailMinutes = a.CheckpointEmailMinutes;
            if (apply.Contains("Forward")) o.Forward = Blank(a.Forward);
        }, by, audit);
        if (problem is not null)
        {
            changes.RemoveAll(c => c.Area == "Audit setting" && c.Applies);
            changes.Add(new("Audit settings", "Not changed", false, problem));
        }
    }

    private void CliVersion(ConfigDocument doc, AuditActor? by, List<ConfigChange> changes)
    {
        Version? wanted = doc.Cli is null ? null : System.Version.TryParse(doc.Cli, out var v) ? v : null;
        if (doc.Cli is not null && wanted is null)
        {
            changes.Add(new("CLI", $"Use fuseraft {doc.Cli}", false, "That isn't a version."));
            return;
        }
        if (wanted == cli.Active) return;
        var label = wanted is null ? "the bundled CLI" : $"fuseraft {wanted}";
        if (!cli.Enabled)
        {
            changes.Add(new("CLI", $"Use {label}", false, "Switching the CLI is turned off here (Fuseraft:Cli:Updates)."));
            return;
        }
        if (wanted is not null && !cli.Installed().Any(i => i.Version == wanted))
        {
            changes.Add(new("CLI", $"Use {label}", false,
                cli.Allowed(wanted) ? "It isn't installed here. Install it from CLI versions on the System page." : $"It's older than this server's bundled CLI {cli.Bundled.Version}."));
            return;
        }
        try
        {
            if (by is not null) cli.Use(wanted, by);
            changes.Add(new("CLI", $"Use {label}", true));
        }
        catch (CliUpdateException ex)
        {
            changes.Add(new("CLI", $"Use {label}", false, ex.Message));
        }
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

public sealed class ConfigImportException(string message) : Exception(message);
