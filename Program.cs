using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;
using fuseraft.Web.Components;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Backups;
using fuseraft.Web.Services.Themes;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Daemons;
using fuseraft.Web.Services.Email;
using fuseraft.Web.Services.Mcp;
using fuseraft.Web.Services.Relay;
using fuseraft.Web.Services.Sandbox;
using fuseraft.Web.Services.Users;
using fuseraft.Web.Services.Webhooks;

if (args is ["users", .. var userArgs])
    return UsersCommand.Run(userArgs);
if (args is ["invites", .. var inviteArgs])
    return InvitesCommand.Run(inviteArgs);
if (args is ["relay", .. var relayArgs])
    return await RelayHost.RunAsync(relayArgs);
if (args is ["healthcheck", .. var probeArgs])
    return await Health.RunProbeAsync(probeArgs, Console.Out);
// Without this, ASP.NET would take --version as a setting and start the server.
if (InfoCommand.TryRun(args, Console.Out) is { } infoExit)
    return infoExit;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args            = args,
    ContentRootPath = InstallFolder.ContentRoot(args, Directory.GetCurrentDirectory(), AppContext.BaseDirectory),
});

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.Configure<FuseraftCliOptions>(builder.Configuration.GetSection("Fuseraft"));
builder.Services.Configure<WebOptions>(builder.Configuration.GetSection("Fuseraft"));
builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection("Auth"));
builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection("Fuseraft:Email"));
builder.Services.Configure<WebhookOptions>(builder.Configuration.GetSection("Fuseraft:Webhooks"));
builder.Services.Configure<SandboxOptions>(builder.Configuration.GetSection("Fuseraft:Sandbox"));
builder.Services.Configure<CliUpdateOptions>(builder.Configuration.GetSection("Fuseraft:Cli"));
builder.Services.Configure<BackupOptions>(builder.Configuration.GetSection("Fuseraft:Backups"));
builder.Services.Configure<WebUpdateOptions>(builder.Configuration.GetSection("Fuseraft:Updates"));

var web  = builder.Configuration.GetSection("Fuseraft").Get<WebOptions>() ?? new WebOptions();
var auth = builder.Configuration.GetSection("Auth").Get<AuthOptions>() ?? new AuthOptions();

// Holds the accounts and the keys that sign their cookies, so only the server's OS user may read it.
Directory.CreateDirectory(web.ResolvedDataDirectory);
if (!OperatingSystem.IsWindows())
    File.SetUnixFileMode(web.ResolvedDataDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

// A restore an admin staged is swapped in now, before the keys or any store are read.
var backupOptions = builder.Configuration.GetSection("Fuseraft:Backups").Get<BackupOptions>() ?? new BackupOptions();
string? restored = null;
try
{
    restored = BackupService.ApplyPendingRestore(web.ResolvedDataDirectory, FuseraftHome.Root,
        string.IsNullOrWhiteSpace(backupOptions.Directory) ? null : Path.GetFullPath(Environment.ExpandEnvironmentVariables(backupOptions.Directory.Trim())));
    if (restored is not null) Console.WriteLine(restored);
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine($"A pending restore couldn't be applied: {ex.Message}. The data directory may be partly restored; see its {BackupService.BeforeRestorePrefix}* folder.");
    throw;
}

// Persisted so sign-ins survive a restart.
var keysDirectory  = Path.Combine(web.ResolvedDataDirectory, "keys");
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("fuseraft-web")
    .PersistKeysToFileSystem(new DirectoryInfo(keysDirectory));
if (!string.IsNullOrWhiteSpace(web.KeyCertificate))
{
    var keyCertificate = WebOptions.LoadKeyCertificate(web.KeyCertificate,
        Environment.GetEnvironmentVariable(WebOptions.KeyCertificatePasswordVariable));
    // Keys aren't looked up in a certificate store on Linux, so name the certificate for decrypting too.
    dataProtection.ProtectKeysWithCertificate(keyCertificate).UnprotectKeysWithAnyCertificate(keyCertificate);
}
else if (OperatingSystem.IsWindows())
    dataProtection.ProtectKeysWithDpapi();

var authentication = builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name         = "fuseraft-web";
        o.Cookie.HttpOnly     = true;
        o.Cookie.SameSite     = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan      = TimeSpan.FromHours(auth.SessionHours);
        o.SlidingExpiration   = true;
        o.LoginPath           = "/login";
        o.AccessDeniedPath    = "/access-denied";
        o.Events.OnValidatePrincipal = UserClaims.ValidateAsync;
    });
if (auth.Oidc.Enabled)
    authentication.AddOpenIdConnect(OpenIdConnectDefaults.AuthenticationScheme, o => OidcSignIn.Configure(o, auth.Oidc));

builder.Services.AddAuthorization(o =>
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("sign-in", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.AddSingleton(sp => AuditConfig.For(builder.Configuration, web, sp.GetRequiredService<ILogger<AuditConfig>>()));
builder.Services.AddSingleton(sp => ServerAudit.For(web, sp.GetRequiredService<AuditConfig>(), sp.GetRequiredService<ILogger<ServerAudit>>()));
builder.Services.AddSingleton<UserStore>();
builder.Services.AddSingleton(sp => new InviteStore(Path.Combine(web.ResolvedDataDirectory, "invites.json"), sp.GetRequiredService<ServerAudit>()));
builder.Services.AddSingleton<TwoStepService>();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<WorkspaceAccess>();

builder.Services.AddSingleton<Sandbox>();
builder.Services.AddHostedService<EgressProxy>();
builder.Services.AddSingleton<FuseraftCli>();
builder.Services.AddSingleton<ICliReleaseSource, GitHubCliReleases>();
builder.Services.AddSingleton<ManagedCli>();
builder.Services.AddSingleton<ConfigTransfer>();
builder.Services.AddSingleton<BackupService>();
builder.Services.AddHostedService<BackupTicker>();
builder.Services.AddSingleton<WebUpdates>();
builder.Services.AddSingleton<ThemeStore>();
builder.Services.AddHostedService<WebUpdateTicker>();
builder.Services.AddSingleton(sp => new SystemInfo(sp.GetRequiredService<IOptions<FuseraftCliOptions>>(), sp.GetRequiredService<IOptions<WebOptions>>()));
builder.Services.AddSingleton<HitlBroker>();
builder.Services.AddSingleton<SessionHostService>();
builder.Services.AddSingleton<PluginCatalogService>();
builder.Services.AddSingleton<ModelProfileRegistry>();
builder.Services.AddSingleton<ReplService>();
builder.Services.AddSingleton<NotificationService>();
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddSingleton<EmailConfirmation>();
builder.Services.AddHostedService<EmailNotifier>();
builder.Services.AddSingleton(sp => new WebhookStore(Path.Combine(web.ResolvedDataDirectory, "webhooks.json"),
    sp.GetRequiredService<IDataProtectionProvider>(), sp.GetRequiredService<ILogger<WebhookStore>>(), sp.GetRequiredService<ServerAudit>()));
builder.Services.AddSingleton<WebhookClient>();
builder.Services.AddSingleton<WebhookNotifier>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<WebhookNotifier>());
builder.Services.AddSingleton(sp => new DaemonStore(Path.Combine(web.ResolvedDataDirectory, "daemons.json"),
    sp.GetRequiredService<IDataProtectionProvider>(), sp.GetRequiredService<ILogger<DaemonStore>>()));
builder.Services.AddSingleton<DaemonService>();
builder.Services.AddSingleton<fuseraft.Web.Services.Daemons.DaemonBots>();
builder.Services.AddSingleton(_ => new fuseraft.Web.Services.AuditWitness(Path.Combine(web.ResolvedDataDirectory, "audit-heads.json")));
builder.Services.AddSingleton<AuditSources>();
builder.Services.AddSingleton(sp => new McpServerStore(Path.Combine(web.ResolvedDataDirectory, "mcp-servers.json"),
    sp.GetRequiredService<IDataProtectionProvider>(), sp.GetRequiredService<ILogger<McpServerStore>>(), sp.GetRequiredService<ServerAudit>()));
builder.Services.AddSingleton<McpProbe>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<DaemonService>());
builder.Services.AddSingleton(sp => new fuseraft.Web.Services.Crews.CrewStore(web.ResolvedDataDirectory,
    sp.GetRequiredService<ServerAudit>(), sp.GetRequiredService<ILogger<fuseraft.Web.Services.Crews.CrewStore>>()));
builder.Services.AddSingleton<fuseraft.Web.Services.Crews.CrewHost>();
builder.Services.AddHostedService<fuseraft.Web.Services.Crews.CrewTicker>();
builder.Services.AddScoped<fuseraft.Web.Services.Crews.CrewService>();
builder.Services.AddSingleton<ScheduleTicker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ScheduleTicker>());
builder.Services.AddHostedService<RelayAdopter>();
// Last, so they stop first: the final checkpoint still has the webhooks to go to.
builder.Services.AddSingleton(sp => new AuditForwarder(sp.GetRequiredService<ServerAudit>(), sp.GetRequiredService<AuditConfig>(),
    Path.Combine(web.ResolvedDataDirectory, "audit-forwarded"), Console.Out, sp.GetRequiredService<ILogger<AuditForwarder>>()));
builder.Services.AddHostedService(sp => sp.GetRequiredService<AuditForwarder>());
builder.Services.AddSingleton<AuditLineSender>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AuditLineSender>());
builder.Services.AddSingleton<AuditCheckpoints>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AuditCheckpoints>());

// These act on one user's fuseraft home, so each circuit gets its own, bound to the signed-in account.
builder.Services.AddScoped(sp => new ContextService(UserCli(sp), sp.GetRequiredService<WorkspaceAccess>()));
builder.Services.AddScoped(sp => new BotService(UserCli(sp), sp.GetRequiredService<WorkspaceAccess>()));
builder.Services.AddScoped(sp => new MemoryService(UserCli(sp)));
builder.Services.AddScoped(sp => new SettingsService(UserCli(sp), sp.GetRequiredService<ServerAudit>()));
builder.Services.AddScoped(sp => new ScheduleService(UserCli(sp), sp.GetRequiredService<WorkspaceAccess>(), sp.GetRequiredService<ServerAudit>()));
builder.Services.AddScoped<ConfigFiles>();
builder.Services.AddScoped(sp => new ConfigService(UserCli(sp), sp.GetRequiredService<WorkspaceAccess>(), sp.GetRequiredService<ModelProfileService>()));
builder.Services.AddScoped(sp => new OrchestrationTemplateService(UserCli(sp), sp.GetRequiredService<WorkspaceAccess>()));
builder.Services.AddScoped(sp => sp.GetRequiredService<ModelProfileRegistry>().For(sp.GetRequiredService<CurrentUser>().User));
builder.Services.AddScoped(sp => new ModelCatalogService(UserCli(sp), sp.GetRequiredService<ModelProfileService>()));
builder.Services.AddScoped(sp => new CliModelImport(UserCli(sp)));
builder.Services.AddScoped<WorkspaceService>();

builder.Services.AddFuseraftHealth();
builder.Services.AddFuseraftMetrics(builder.Configuration);

var app = builder.Build();
// Which CLI runs (an installed one or the bundled one) is settled before anything runs it.
await app.Services.GetRequiredService<ManagedCli>().InitializeAsync();
if (restored is not null)
    app.Services.GetRequiredService<ServerAudit>().Record(AuditEvents.System, AuditEvents.RestoreApplied, AuditActor.System, "restore", restored);
if (await app.Services.GetRequiredService<Sandbox>().CheckAsync() is { } sandboxProblem)
{
    Console.Error.WriteLine($"fuseraft-web: Fuseraft:Sandbox:Enabled is on, but {sandboxProblem}");
    return 1;
}
if (web.Audit.Problem() is { } auditProblem)
{
    Console.Error.WriteLine($"fuseraft-web: {auditProblem}");
    return 1;
}
app.Services.GetRequiredService<ServerAudit>().ApplyFileModes();
WebMetrics.Observe(app.Services);
if (string.IsNullOrWhiteSpace(web.KeyCertificate) && !OperatingSystem.IsWindows())
    app.Logger.LogInformation("The data-protection keys in {Keys} aren't encrypted, so anyone who can read them can forge sign-ins " +
        "and decrypt saved daemon tokens; the directory is readable only by this user. Set Fuseraft:KeyCertificate to encrypt them.",
        keysDirectory);

app.UseSecurityHeaders();
if (!app.Environment.IsDevelopment())
    app.UseHsts();

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets().AllowAnonymous();
app.MapFuseraftHealth();
app.MapAccountEndpoints();
app.MapAuditEndpoints();
app.MapBackupEndpoints();
app.MapThemeEndpoints();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Lifetime.ApplicationStarted.Register(() => AnnounceStartup(app));

app.Run();
return 0;

static FuseraftCli UserCli(IServiceProvider sp) =>
    sp.GetRequiredService<FuseraftCli>().ForUser(sp.GetRequiredService<CurrentUser>().User);

static void AnnounceStartup(WebApplication app)
{
    var log       = app.Services.GetRequiredService<ILogger<UserStore>>();
    var users     = app.Services.GetRequiredService<UserStore>();
    var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses ?? [];

    foreach (var address in addresses)
        if (address.StartsWith("http://") && !IsLoopback(address))
            log.LogWarning(
                "Serving plain HTTP on {Address}. Sign-in cookies and passwords cross the network unencrypted; " +
                "serve HTTPS or put fuseraft-web behind a TLS reverse proxy.", address);

    if (users.SetupCode is { } code)
    {
        var first = addresses.FirstOrDefault()?.Replace("://0.0.0.0", "://localhost").Replace("://[::]", "://localhost")
                    ?? "http://localhost:5000";
        log.LogWarning(
            "There are no accounts yet. Create the first admin at {Url}/setup?code={Code} " +
            "or with 'fuseraft-web users add <name> --admin'.", first.TrimEnd('/'), code);
    }

    if (app.Services.GetRequiredService<IOptions<AuthOptions>>().Value is { LocalAccounts: false, Oidc.Enabled: false })
        log.LogError("Auth:LocalAccounts is off and no OIDC provider is configured, so no one can sign in.");
}

static bool IsLoopback(string address)
{
    var host = new Uri(address.Replace("://+", "://0.0.0.0").Replace("://*", "://0.0.0.0")).Host.Trim('[', ']');
    return host == "localhost" || (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));
}
