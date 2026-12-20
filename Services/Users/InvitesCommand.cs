using fuseraft.Web.Services.Audit;

namespace fuseraft.Web.Services.Users;

/// <summary><c>fuseraft-web invites …</c>: make and revoke invite codes from a shell.</summary>
public static class InvitesCommand
{
    private const string Usage = """
        Usage:
          fuseraft-web invites list
          fuseraft-web invites add [--uses <n>] [--days <n>] [--note <text>]   prints the code once
          fuseraft-web invites revoke <id>
        """;

    public static int Run(string[] args)
    {
        var config = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables()
            .Build();
        var web   = config.GetSection("Fuseraft").Get<WebOptions>() ?? new WebOptions();
        var audit = ServerAudit.For(web, AuditConfig.For(config, web));
        var store = new InviteStore(Path.Combine(web.ResolvedDataDirectory, "invites.json"), audit);
        try
        {
            return Execute(store, args, Console.Out);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        finally
        {
            audit.Dispose();
            if (audit.Waiting > 0) Console.Error.WriteLine($"Warning: couldn't record this in the audit log {audit.Path}.");
        }
    }

    internal static int Execute(InviteStore store, string[] args, TextWriter output)
    {
        switch (args)
        {
            case ["list"]:
                foreach (var i in store.All)
                    output.WriteLine($"{i.Id}  {i.Uses}/{i.MaxUses} used  expires {i.Expires?.ToString("u") ?? "never"}  {i.Note}");
                if (store.All.Count == 0) output.WriteLine("No invite codes.");
                return 0;

            case ["add", .. var rest]:
                int uses = 1;
                int? days = null;
                string? note = null;
                for (var n = 0; n < rest.Length; n++)
                {
                    string Value() => n + 1 < rest.Length ? rest[++n] : throw new ArgumentException($"{rest[n]} needs a value.");
                    switch (rest[n])
                    {
                        case "--uses": uses = int.TryParse(Value(), out var u) ? u : throw new ArgumentException("--uses takes a number."); break;
                        case "--days": days = int.TryParse(Value(), out var d) && d > 0 ? d : throw new ArgumentException("--days takes a positive number."); break;
                        case "--note": note = Value(); break;
                        default: throw new ArgumentException(Usage);
                    }
                }
                var (invite, code) = store.Create(uses, days is { } x ? TimeSpan.FromDays(x) : null, note, AuditActor.Shell);
                output.WriteLine(code);
                output.WriteLine($"Invite {invite.Id}: {uses} use(s), expires {invite.Expires?.ToString("u") ?? "never"}. Sign up at /signup.");
                return 0;

            case ["revoke", var id]:
                store.Revoke(id, AuditActor.Shell);
                output.WriteLine($"Revoked {id}.");
                return 0;

            default:
                output.WriteLine(Usage);
                return args is [] or ["--help"] or ["-h"] ? 0 : 1;
        }
    }
}
