using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace fuseraft.Web.Services.Users;

/// <summary>The <c>Auth</c> section: how people sign in and where new accounts may work.</summary>
public sealed class AuthOptions
{
    /// <summary>Username and password sign-in. Turn off to allow OIDC only.</summary>
    public bool LocalAccounts { get; set; } = true;

    /// <summary>
    /// Where a new non-admin account may work: <c>{data}</c> is <see cref="WebOptions.DataDirectory"/>,
    /// <c>{user}</c> the username. Admins can change each account's roots on the Users page.
    /// </summary>
    public string DefaultWorkspaceRoot { get; set; } = "{data}/workspaces/{user}";

    /// <summary>How long a sign-in lasts without activity.</summary>
    public double SessionHours { get; set; } = 12;

    /// <summary>Whose password sign-ins must also take a code from an authenticator app. Single sign-on leaves that to the provider.</summary>
    public TwoStepPolicy RequireTwoStep { get; set; } = TwoStepPolicy.None;

    public OidcOptions Oidc { get; set; } = new();
}

public enum TwoStepPolicy { None, Admins, Everyone }

public sealed class OidcOptions
{
    public string? Authority    { get; set; }
    public string? ClientId     { get; set; }
    public string? ClientSecret { get; set; }
    /// <summary>The sign-in button's label.</summary>
    public string  DisplayName  { get; set; } = "single sign-on";
    public List<string> Scopes  { get; set; } = ["openid", "profile", "email"];

    /// <summary>Create an account on first sign-in for an allowed email; otherwise an admin links accounts first.</summary>
    public bool AutoProvision { get; set; }
    /// <summary>Email domains (<c>example.com</c>) whose users may be created on first sign-in.</summary>
    public List<string> AllowedEmailDomains { get; set; } = [];
    /// <summary>Emails that are admins when their account is created.</summary>
    public List<string> AdminEmails { get; set; } = [];

    public bool Enabled => !string.IsNullOrWhiteSpace(Authority) && !string.IsNullOrWhiteSpace(ClientId);
}

/// <summary>Where the server keeps its own state, from <c>Fuseraft:DataDirectory</c>.</summary>
public sealed class WebOptions
{
    public string DataDirectory { get; set; } = "~/.fuseraft-web";

    /// <summary>Tick every user's <c>fuseraft schedule run</c> once a minute, so scheduled jobs run without cron.</summary>
    public bool RunSchedules { get; set; } = true;

    /// <summary>Tick every shared crew's <c>fuseraft bot tick</c> once a minute, so its bots' triggers fire here.</summary>
    public bool RunCrews { get; set; } = true;

    /// <summary>
    /// Run shared crews' bots without the sandbox (<c>Fuseraft:Sandbox:Enabled</c> off). They then get none of the
    /// server's environment, but run as the server's account and can read whatever it can, so a member who can wake or
    /// message a bot can reach it. Off by default: crews run only in the sandbox.
    /// </summary>
    public bool UnsandboxedCrews { get; set; }

    /// <summary>The longest one crew's <c>bot tick</c> may run, in minutes, before it's stopped.</summary>
    public int CrewTickMinutes { get; set; } = 120;

    /// <summary>
    /// A .pfx whose key encrypts the data-protection keys in <c>keys/</c> (which sign cookies and encrypt saved daemon
    /// tokens). Its password comes from <see cref="KeyCertificatePasswordVariable"/>. Keep it somewhere other than the
    /// data directory, such as a mounted secret, so a copy of that directory alone can't decrypt anything.
    /// Without one, the keys are encrypted with DPAPI on Windows and stored unencrypted elsewhere.
    /// </summary>
    public string? KeyCertificate { get; set; }

    public const string KeyCertificatePasswordVariable = "FUSERAFT_WEB_KEY_CERT_PASSWORD";

    /// <summary>The address people reach this server at, such as <c>https://fuseraft.example.com</c>, for links in emails.</summary>
    public string? PublicUrl { get; set; }

    /// <summary>The server's audit log (<c>audit.jsonl</c> in the data directory).</summary>
    public AuditOptions Audit { get; set; } = new();

    public string ResolvedDataDirectory => ExpandHome(DataDirectory);

    /// <summary>Loads <see cref="KeyCertificate"/>, or throws with a message that says what's wrong with it.</summary>
    public static X509Certificate2 LoadKeyCertificate(string path, string? password)
    {
        var full = ExpandHome(path);
        if (!File.Exists(full)) throw new InvalidOperationException($"Fuseraft:KeyCertificate {full} doesn't exist.");
        X509Certificate2 cert;
        try { cert = X509CertificateLoader.LoadPkcs12FromFile(full, password); }
        catch (CryptographicException ex)
        {
            throw new InvalidOperationException(
                $"Couldn't load Fuseraft:KeyCertificate {full} (is {KeyCertificatePasswordVariable} set?): {ex.Message}", ex);
        }
        if (!cert.HasPrivateKey) throw new InvalidOperationException($"Fuseraft:KeyCertificate {full} has no private key.");
        // XML encryption, which data protection uses for keys, only takes RSA.
        if (cert.GetRSAPublicKey() is null) throw new InvalidOperationException($"Fuseraft:KeyCertificate {full} must have an RSA key.");
        return cert;
    }

    internal static string ExpandHome(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        path = path.Trim();
        if (path == "~") return home;
        if (path.StartsWith("~/") || path.StartsWith("~\\")) path = Path.Combine(home, path[2..]);
        return Path.GetFullPath(path);
    }
}

public sealed class AuditOptions
{
    /// <summary>Record the address each sign-in and change came from. They help an investigation, but they're personal data.</summary>
    public bool RecordAddresses { get; set; } = true;

    /// <summary>How often the logs' heads go to admins' webhooks that take audit checkpoints, when they changed; 0 for never.</summary>
    public int CheckpointMinutes { get; set; } = 60;

    /// <summary>Addresses, comma-separated, that are emailed the logs' heads: someone who can't change this server.</summary>
    public string? CheckpointEmail { get; set; }

    /// <summary>How often the heads are emailed to <see cref="CheckpointEmail"/>, when they changed.</summary>
    public int CheckpointEmailMinutes { get; set; } = 1440;

    /// <summary><c>stdout</c> to also print every line of the server's log there, as written, for the container's or journald's logs.</summary>
    public string? Forward { get; set; }

    /// <summary>Start a new file of the server's audit log once the current one is this many megabytes; 0 never does.</summary>
    public int RotateMb { get; set; } = 50;

    /// <summary>Where the server's audit log is kept, if not in the data directory: somewhere a log forwarder may read.</summary>
    public string? Directory { get; set; }

    /// <summary>Make the audit log's files readable by the server account's group (mode 640), for a forwarder running as another user.</summary>
    public bool GroupReadable { get; set; }

    public string ResolvedDirectory(WebOptions web) =>
        string.IsNullOrWhiteSpace(Directory) ? web.ResolvedDataDirectory : Path.GetFullPath(Environment.ExpandEnvironmentVariables(Directory.Trim()));

    public IReadOnlyList<string> CheckpointEmails =>
        [.. (CheckpointEmail ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    public bool ForwardsToStdout => string.Equals(Forward?.Trim(), "stdout", StringComparison.OrdinalIgnoreCase);

    /// <summary>What's wrong with these settings, or null.</summary>
    public string? Problem() =>
        !string.IsNullOrWhiteSpace(Forward) && !ForwardsToStdout
            ? $"Fuseraft:Audit:Forward is \"{Forward}\"; the only place lines can go is \"stdout\"."
            : CheckpointMinutes < 0 || CheckpointEmailMinutes < 0 || RotateMb < 0
                ? "Fuseraft:Audit:CheckpointMinutes, CheckpointEmailMinutes and RotateMb can't be negative."
                : GroupReadable && string.IsNullOrWhiteSpace(Directory)
                    ? "Fuseraft:Audit:GroupReadable needs Fuseraft:Audit:Directory: the data directory stays private to the server's account."
                    : null;
}
