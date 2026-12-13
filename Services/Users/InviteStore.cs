using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using fuseraft.Web.Services.Audit;

namespace fuseraft.Web.Services.Users;

/// <summary>An invite code, as kept: only its hash, so <c>invites.json</c> can't be used to sign up.</summary>
public sealed class Invite
{
    public required string Id        { get; init; }
    public required string CodeHash  { get; init; }
    public string?         Note      { get; set; }
    public int             MaxUses   { get; set; } = 1;
    public int             Uses      { get; set; }
    public DateTimeOffset? Expires   { get; set; }
    public string?         CreatedBy { get; init; }
    public DateTimeOffset  Created   { get; init; } = DateTimeOffset.UtcNow;
    /// <summary>The names of the accounts made with it.</summary>
    public List<string>    UsedBy    { get; init; } = [];

    public bool IsUsable(DateTimeOffset now) => Uses < MaxUses && (Expires is null || Expires > now);
}

/// <summary>
/// Invite codes that let someone without an account create one at <c>/signup</c>, a non-admin, kept in
/// <c>invites.json</c> in the data directory (mode 600). A code is shown once, when it's made.
/// </summary>
public sealed class InviteStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
    };

    private readonly Lock _lock = new();
    private readonly string _path;
    private readonly List<Invite> _invites;
    private readonly ServerAudit _audit;

    public InviteStore(string path, ServerAudit audit)
    {
        _path    = path;
        _audit   = audit;
        _invites = File.Exists(path) ? JsonSerializer.Deserialize<List<Invite>>(File.ReadAllText(path), JsonOpts) ?? [] : [];
    }

    public event Action? Changed;

    /// <summary>Tests set the clock.</summary>
    internal Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    public IReadOnlyList<Invite> All
    {
        get { lock (_lock) return [.. _invites.OrderByDescending(i => i.Created)]; }
    }

    /// <summary>A new invite and its code, which isn't kept and can't be shown again.</summary>
    public (Invite Invite, string Code) Create(int maxUses, TimeSpan? lifetime, string? note, AuditActor by)
    {
        if (maxUses is < 1 or > 1000) throw new ArgumentException("An invite can be used 1 to 1000 times.");
        var code   = NewCode();
        var invite = new Invite
        {
            Id        = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)),
            CodeHash  = Hash(code),
            Note      = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            MaxUses   = maxUses,
            Expires   = lifetime is { } l ? Now() + l : null,
            CreatedBy = by.Name,
            Created   = Now(),
        };
        lock (_lock)
        {
            _invites.Add(invite);
            Persist();
        }
        var expires = invite.Expires is { } e ? $"expires {e:u}" : "never expires";
        _audit.Record(AuditEvents.Invite, AuditEvents.InviteCreated, by, invite.Id,
            $"{maxUses} use{(maxUses == 1 ? "" : "s")}, {expires}{(invite.Note is { } n ? $", note: {n}" : "")}");
        Changed?.Invoke();
        return (invite, code);
    }

    /// <summary>Whether <paramref name="code"/> can still be used.</summary>
    public bool IsValid(string? code)
    {
        lock (_lock) return Find(code) is not null;
    }

    /// <summary>
    /// Makes an account with <paramref name="create"/> and counts the use, all while holding the code, so a code meant
    /// for one person can't be used twice at once. Throws <see cref="ArgumentException"/> when the code isn't good.
    /// </summary>
    /// <param name="create">Makes the account, given the invite's id to say how it was made.</param>
    public WebUser Redeem(string? code, Func<string, WebUser> create, AuditActor by)
    {
        WebUser user;
        Invite invite;
        lock (_lock)
        {
            invite = Find(code) ?? throw new ArgumentException("That invite code is wrong, used up or expired.");
            user = create(invite.Id);
            invite.Uses++;
            invite.UsedBy.Add(user.UserName);
            Persist();
        }
        _audit.Record(AuditEvents.Invite, AuditEvents.InviteRedeemed, by, invite.Id, $"by {user.UserName}, use {invite.Uses} of {invite.MaxUses}");
        Changed?.Invoke();
        return user;
    }

    public void Revoke(string id, AuditActor by)
    {
        lock (_lock)
        {
            if (_invites.RemoveAll(i => i.Id == id) == 0) return;
            Persist();
        }
        _audit.Record(AuditEvents.Invite, AuditEvents.InviteRevoked, by, id);
        Changed?.Invoke();
    }

    private Invite? Find(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var hash = Hash(code.Trim());
        var now  = Now();
        return _invites.FirstOrDefault(i =>
            CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(i.CodeHash), Encoding.ASCII.GetBytes(hash)) && i.IsUsable(now));
    }

    private void Persist()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_invites, JsonOpts));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temp, _path, overwrite: true);
    }

    // About 79 bits, in groups people can read out: abcd-efgh-ijkl-mnop.
    private static string NewCode()
    {
        const string alphabet = "abcdefghjkmnpqrstuvwxyz23456789";
        var chars = new char[16];
        for (var i = 0; i < chars.Length; i++) chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        var s = new string(chars);
        return $"{s[..4]}-{s[4..8]}-{s[8..12]}-{s[12..]}";
    }

    internal static string Hash(string code) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(code.Trim().ToLowerInvariant())));
}
