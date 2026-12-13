using System.Globalization;
using System.Text.Json;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Audit;

/// <summary>
/// The audit settings in force: a value in the server's configuration (<c>Fuseraft:Audit:*</c>, in a file or the
/// environment) wins and can't be changed from the browser; any other an admin may change on the Audit page, saved in
/// <c>audit-settings.json</c> in the data directory and applied at once. <c>Directory</c> and <c>GroupReadable</c> are
/// configuration only. Every change is recorded in the audit log, with what it was and what it became.
/// </summary>
public sealed class AuditConfig
{
    /// <summary>The settings an admin may change, by their configuration names.</summary>
    public static readonly string[] Editable =
        ["RecordAddresses", "RotateMb", "CheckpointMinutes", "CheckpointEmail", "CheckpointEmailMinutes", "Forward"];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly AuditOptions _configured;
    private readonly HashSet<string> _locked;
    private readonly string? _path;
    private readonly ILogger? _log;
    private readonly Lock _lock = new();
    private Dictionary<string, JsonElement> _saved;
    private AuditOptions _current;

    /// <param name="configured">The values from configuration, with defaults for the rest.</param>
    /// <param name="locked">The names set in configuration.</param>
    /// <param name="path">Where an admin's changes are saved; null keeps them in memory only.</param>
    public AuditConfig(AuditOptions configured, IEnumerable<string> locked, string? path, ILogger? log = null)
    {
        _configured = configured;
        _locked     = new HashSet<string>(locked, StringComparer.OrdinalIgnoreCase);
        _path       = path;
        _log        = log;
        _saved      = Load();
        _current    = Effective();
    }

    /// <summary>Fixed settings, for tests and for code with no configuration.</summary>
    public static AuditConfig Fixed(AuditOptions options) => new(options, Editable, null);

    /// <summary>The settings for a server or command reading <paramref name="config"/>, with an admin's changes from the data directory.</summary>
    public static AuditConfig For(IConfiguration config, WebOptions web, ILogger? log = null)
    {
        var section = config.GetSection("Fuseraft:Audit");
        var locked = Editable.Where(name => section[name] is not null);
        return new AuditConfig(web.Audit, locked, Path.Combine(web.ResolvedDataDirectory, "audit-settings.json"), log);
    }

    /// <summary>The settings in force now. A copy: change them with <see cref="Update"/>.</summary>
    public AuditOptions Current
    {
        get { lock (_lock) return Copy(_current); }
    }

    /// <summary>Raised after an admin changed a setting.</summary>
    public event Action? Changed;

    /// <summary>Whether the setting is fixed by the server's configuration.</summary>
    public bool IsLocked(string name) => _locked.Contains(name);

    /// <summary>
    /// Applies <paramref name="change"/> to a copy of the settings in force and, if the result is allowed, saves it and
    /// records each changed value in <paramref name="audit"/>. Returns why it can't, or null.
    /// </summary>
    public string? Update(Action<AuditOptions> change, AuditActor by, ServerAudit? audit)
    {
        List<string> changes;
        bool addressed;
        lock (_lock)
        {
            addressed = _current.RecordAddresses;
            var next = Copy(_current);
            change(next);
            Normalize(next);
            changes = [];
            foreach (var name in Editable)
            {
                var (before, after) = (Value(_current, name), Value(next, name));
                if (before == after) continue;
                if (IsLocked(name)) return $"{Label(name)} is set in the server's configuration (Fuseraft:Audit:{name}), so it can't be changed here.";
                changes.Add($"{Label(name)} {Show(name, before)} → {Show(name, after)}");
            }
            if (changes.Count == 0) return null;
            if (Problem(next) is { } problem) return problem;

            var saved = new Dictionary<string, JsonElement>(_saved);
            foreach (var name in Editable.Where(n => !IsLocked(n)))
                saved[name] = JsonSerializer.SerializeToElement(Value(next, name));
            if (!Save(saved)) return "The settings couldn't be saved; see the server's log.";
            _saved   = saved;
            _current = Effective();
        }
        // Turning address recording off is itself recorded with the address, under the setting it was made under.
        audit?.Record(AuditEvents.Audit, AuditEvents.SettingsChanged, by, "audit settings", string.Join("; ", changes),
            withAddress: addressed);
        Changed?.Invoke();
        return null;
    }

    /// <summary>What's wrong with settings an admin entered, or null.</summary>
    internal static string? Problem(AuditOptions o)
    {
        if (o.Problem() is { } problem) return problem.Replace("Fuseraft:Audit:", "");
        foreach (var address in o.CheckpointEmails)
            if (address.Count(c => c == '@') != 1 || address.StartsWith('@') || address.EndsWith('@') || address.Any(char.IsWhiteSpace))
                return $"\"{address}\" isn't an email address.";
        return null;
    }

    public static string Label(string name) => name switch
    {
        "RecordAddresses"        => "record addresses",
        "RotateMb"               => "new file at (MB)",
        "CheckpointMinutes"      => "webhook checkpoints every (minutes)",
        "CheckpointEmail"        => "checkpoint email addresses",
        "CheckpointEmailMinutes" => "checkpoint emails every (minutes)",
        "Forward"                => "print lines to standard output",
        _                        => name,
    };

    private static string Show(string name, string? value) =>
        name == "Forward" ? (value == "stdout" ? "on" : value is null ? "off" : value)
        : name == "RecordAddresses" ? (value == "True" ? "on" : "off")
        : string.IsNullOrEmpty(value) ? "(none)" : value;

    private static string? Value(AuditOptions o, string name) => name switch
    {
        "RecordAddresses"        => o.RecordAddresses.ToString(),
        "RotateMb"               => o.RotateMb.ToString(CultureInfo.InvariantCulture),
        "CheckpointMinutes"      => o.CheckpointMinutes.ToString(CultureInfo.InvariantCulture),
        "CheckpointEmail"        => string.Join(", ", o.CheckpointEmails),
        "CheckpointEmailMinutes" => o.CheckpointEmailMinutes.ToString(CultureInfo.InvariantCulture),
        "Forward"                => string.IsNullOrWhiteSpace(o.Forward) ? null : o.Forward.Trim().ToLowerInvariant(),
        _                        => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static void Normalize(AuditOptions o)
    {
        o.CheckpointEmail = o.CheckpointEmails.Count == 0 ? null : string.Join(", ", o.CheckpointEmails);
        o.Forward = string.IsNullOrWhiteSpace(o.Forward) ? null : o.Forward.Trim().ToLowerInvariant();
    }

    private AuditOptions Effective()
    {
        var o = Copy(_configured);
        foreach (var (name, value) in _saved)
        {
            if (IsLocked(name)) continue;
            try
            {
                switch (name)
                {
                    case "RecordAddresses":        o.RecordAddresses = bool.Parse(value.GetString()!); break;
                    case "RotateMb":               o.RotateMb = int.Parse(value.GetString()!, CultureInfo.InvariantCulture); break;
                    case "CheckpointMinutes":      o.CheckpointMinutes = int.Parse(value.GetString()!, CultureInfo.InvariantCulture); break;
                    case "CheckpointEmail":        o.CheckpointEmail = value.ValueKind == JsonValueKind.Null ? null : value.GetString(); break;
                    case "CheckpointEmailMinutes": o.CheckpointEmailMinutes = int.Parse(value.GetString()!, CultureInfo.InvariantCulture); break;
                    case "Forward":                o.Forward = value.ValueKind == JsonValueKind.Null ? null : value.GetString(); break;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException or OverflowException)
            {
                _log?.LogWarning("{Name} in {Path} isn't valid; using the configured value", name, _path);
            }
        }
        // A file edited by hand mustn't turn on something the server refuses at startup.
        if (Problem(o) is { } problem)
        {
            _log?.LogWarning("The saved audit settings in {Path} aren't valid ({Problem}); using the configured ones", _path, problem);
            return Copy(_configured);
        }
        return o;
    }

    private Dictionary<string, JsonElement> Load()
    {
        if (_path is null || !File.Exists(_path)) return [];
        try { return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(_path)) ?? []; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _log?.LogWarning(ex, "Couldn't read {Path}; using the configured audit settings", _path);
            return [];
        }
    }

    private bool Save(Dictionary<string, JsonElement> saved)
    {
        if (_path is null) return true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(saved, Json));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tmp, _path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.LogError(ex, "Couldn't save {Path}", _path);
            return false;
        }
    }

    private static AuditOptions Copy(AuditOptions o) => new()
    {
        RecordAddresses = o.RecordAddresses, RotateMb = o.RotateMb, Directory = o.Directory, GroupReadable = o.GroupReadable,
        CheckpointMinutes = o.CheckpointMinutes, CheckpointEmail = o.CheckpointEmail,
        CheckpointEmailMinutes = o.CheckpointEmailMinutes, Forward = o.Forward,
    };
}
