using fuseraft.Web.Services.Audit;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace fuseraft.Web.Services.Crews;

/// <summary>One change to a crew: its members, model, bots or the crew itself.</summary>
public sealed record CrewChange(DateTimeOffset At, string By, string Change);

/// <summary>
/// The shared crews, in <c>&lt;data&gt;/crews.json</c> (mode 600), each with its own folder beside it: its fuseraft home
/// and its model profile. Reread when the file changes, so a member removed is refused at their next action.
/// </summary>
public sealed partial class CrewStore(string dataDirectory, ServerAudit audit, ILogger<CrewStore>? logger = null)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
    };

    private readonly Lock _lock = new();
    private readonly string _path = Path.Combine(dataDirectory, "crews.json");
    private List<Crew> _crews = [];
    private DateTime _loaded;

    public event Action? Changed;

    /// <summary>Copies, so a caller can't change one without going through the store.</summary>
    public IReadOnlyList<Crew> All()
    {
        lock (_lock) return [.. Load().Select(c => c.Copy())];
    }

    public Crew? Find(string? id) => id is null ? null : All().FirstOrDefault(c => c.Id == id);

    /// <summary>The crews <paramref name="userId"/> is a member of.</summary>
    public IReadOnlyList<Crew> For(string userId) => [.. All().Where(c => c.RoleOf(userId) is not null)];

    /// <summary>The folder a crew's state lives in: its home and its model profile.</summary>
    public string Folder(string id) => Path.Combine(dataDirectory, "crews", id);

    /// <summary>The <c>FUSERAFT_HOME</c> its bots run against: their notes, inbox, runs, audit logs and lease.</summary>
    public string Home(string id) => Path.Combine(Folder(id), "home");

    public Crew Create(string name, string project, string ownerId)
    {
        name = name.Trim();
        if (!NamePattern().IsMatch(name))
            throw new ArgumentException("A crew's name is 1 to 40 letters, digits, spaces, - or _.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.Trim()));
        if (!Directory.Exists(full)) throw new ArgumentException($"'{full}' isn't a directory on this server.");
        // Its bots may write anywhere in it, so it mustn't hold this server's data: every account's home, keys and crews.
        var data = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory));
        if (IsUnder(full, data) || IsUnder(data, full) || Path.GetPathRoot(full) == full)
            throw new ArgumentException($"'{full}' can't be a crew's project: it holds, or is in, this server's data directory, or it's a whole drive.");
        Crew created;
        lock (_lock)
        {
            var crews = Load();
            if (crews.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"There's already a crew named '{name}'.");
            if (crews.Any(c => c.Project == full))
                throw new ArgumentException($"'{full}' is already a crew's project.");
            var crew = new Crew
            {
                Id = Guid.NewGuid().ToString("N")[..12], Name = name, Project = full,
                Members = [new CrewMember { UserId = ownerId, Role = CrewRole.Owner }],
            };
            crews.Add(crew);
            Save(crews);
            created = crew.Copy();
        }
        Changed?.Invoke();
        return created;
    }

    /// <summary>Adds a member or changes their role. A crew always keeps an owner.</summary>
    public void SetMember(string crewId, string userId, CrewRole role) => Update(crewId, crew =>
    {
        var member = crew.Members.FirstOrDefault(m => m.UserId == userId);
        if (member is null) crew.Members.Add(new CrewMember { UserId = userId, Role = role });
        else member.Role = role;
        KeepAnOwner(crew);
    });

    public void RemoveMember(string crewId, string userId) => Update(crewId, crew =>
    {
        crew.Members.RemoveAll(m => m.UserId == userId);
        KeepAnOwner(crew);
    });

    /// <summary>Forgets the crew. Its folder (home, notes, audit logs) is kept, for the record.</summary>
    public void Delete(string id)
    {
        lock (_lock)
        {
            var crews = Load();
            if (crews.RemoveAll(c => c.Id == id) > 0) Save(crews);
        }
        Changed?.Invoke();
    }

    private void Update(string id, Action<Crew> change)
    {
        lock (_lock)
        {
            var crews = Load();
            var crew  = crews.FirstOrDefault(c => c.Id == id) ?? throw new KeyNotFoundException("No such crew.");
            var copy  = crew.Copy();
            change(copy);
            crews[crews.IndexOf(crew)] = copy;
            Save(crews);
        }
        Changed?.Invoke();
    }

    /// <summary>Notes a change to a crew in the server's audit log: who made it, what it was, and when.</summary>
    public void Record(string crewId, AuditActor by, string evt, string change)
    {
        audit.Record(AuditEvents.Crew, evt, by, Find(crewId)?.Name ?? crewId, change, scope: Scope(crewId));
        logger?.LogInformation("Crew {Crew}: {By} {Change}", crewId, by.Name, change);
    }

    /// <summary>The audit log's scope for a crew's entries.</summary>
    public static string Scope(string crewId) => $"crew:{crewId}";

    /// <summary>
    /// The last <paramref name="count"/> changes to a crew, newest first: from the audit log, and from the crew's
    /// <c>changes.jsonl</c>, where they were kept before there was one, which is read but no longer written.
    /// </summary>
    public IReadOnlyList<CrewChange> Changes(string crewId, int count = 20)
    {
        var length = audit.Length;
        if (_changes.TryGetValue((crewId, count), out var cached) && cached.Length == length) return cached.Changes;
        var scope = Scope(crewId);
        var logged = audit.Recent(count, e => e.Scope == scope).Select(e => new CrewChange(e.At, e.Actor ?? "", e.Detail ?? e.Event));
        var path = ChangesPath(crewId);
        var older = new List<CrewChange>();
        lock (_lock)
        {
            if (File.Exists(path))
                foreach (var line in File.ReadLines(path).Reverse().Take(count))
                {
                    try { if (JsonSerializer.Deserialize<CrewChange>(line, Line) is { } c) older.Add(c); }
                    catch (JsonException) { /* a line cut short by a crash */ }
                }
        }
        IReadOnlyList<CrewChange> changes = [.. logged.Concat(older).OrderByDescending(c => c.At).Take(count)];
        _changes[(crewId, count)] = (length, changes);
        return changes;
    }

    // Each page render asks; a crew with few changes would otherwise read the whole log every time.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string, int), (long Length, IReadOnlyList<CrewChange> Changes)> _changes = new();

    private string ChangesPath(string crewId) => Path.Combine(Folder(crewId), "changes.jsonl");

    private static readonly JsonSerializerOptions Line = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static bool IsUnder(string path, string dir)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return path.Equals(dir, comparison) || path.StartsWith(dir + Path.DirectorySeparatorChar, comparison);
    }

    private static void KeepAnOwner(Crew crew)
    {
        if (!crew.Members.Any(m => m.Role == CrewRole.Owner))
            throw new InvalidOperationException("A crew needs an owner. Make someone else an owner first.");
    }

    private List<Crew> Load()
    {
        var written = File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : default;
        if (written == _loaded) return _crews;
        try
        {
            _crews = written == default ? [] : JsonSerializer.Deserialize<List<Crew>>(File.ReadAllText(_path), Json) ?? [];
        }
        catch (JsonException ex)
        {
            // Refusing everyone beats guessing who may do what.
            logger?.LogError(ex, "{Path} isn't valid JSON; no crew is available until it's fixed", _path);
            _crews = [];
        }
        _loaded = written;
        return _crews;
    }

    private void Save(List<Crew> crews)
    {
        Directory.CreateDirectory(dataDirectory);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(crews, Json));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temp, _path, overwrite: true);
        _crews  = crews;
        _loaded = File.GetLastWriteTimeUtc(_path);
    }

    [GeneratedRegex(@"^[\p{L}\p{N}][\p{L}\p{N} _-]{0,39}$")]
    private static partial Regex NamePattern();
}
