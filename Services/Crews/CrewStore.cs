using System.Text.Json;
using System.Text.RegularExpressions;

namespace fuseraft.Web.Services.Crews;

/// <summary>
/// The shared crews, in <c>&lt;data&gt;/crews.json</c> (mode 600), each with its own folder beside it: its fuseraft home
/// and its model profile. Reread when the file changes, so a member removed is refused at their next action.
/// </summary>
public sealed partial class CrewStore(string dataDirectory, ILogger<CrewStore>? logger = null)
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
        var full = Path.GetFullPath(project.Trim());
        if (!Directory.Exists(full)) throw new ArgumentException($"'{full}' isn't a directory on this server.");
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
