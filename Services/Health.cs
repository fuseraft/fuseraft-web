using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services;

/// <summary>
/// <c>/healthz</c> (the process answers) and <c>/readyz</c> (it can do its work), for load balancers, orchestrators
/// and the container's HEALTHCHECK. Both answer anonymously with only Healthy, Degraded or Unhealthy; the reason
/// a check failed goes to the server's log, never to the caller.
/// </summary>
public static class Health
{
    public const string LivePath  = "/healthz";
    public const string ReadyPath = "/readyz";
    private const string Ready = "ready";

    public static IServiceCollection AddFuseraftHealth(this IServiceCollection services)
    {
        services.AddHealthChecks()
            .AddCheck<DataDirectoryCheck>("data-directory", tags: [Ready])
            .AddCheck<CliCheck>("fuseraft-cli", tags: [Ready]);
        return services;
    }

    public static void MapFuseraftHealth(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks(LivePath, new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous().DisableRateLimiting();
        app.MapHealthChecks(ReadyPath, new HealthCheckOptions { Predicate = c => c.Tags.Contains(Ready) }).AllowAnonymous().DisableRateLimiting();
    }

    /// <summary>The data directory takes a write: accounts, sessions and the audit log all live there.</summary>
    internal sealed class DataDirectoryCheck(IOptions<WebOptions> web, ILogger<DataDirectoryCheck> log) : IHealthCheck
    {
        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
        {
            var probe = Path.Combine(web.Value.ResolvedDataDirectory, $".health-{Environment.ProcessId}");
            try
            {
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return Task.FromResult(HealthCheckResult.Healthy());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.LogError("Readiness: the data directory {Dir} can't be written: {Error}", web.Value.ResolvedDataDirectory, ex.Message);
                return Task.FromResult(HealthCheckResult.Unhealthy());
            }
        }
    }

    /// <summary>The fuseraft CLI the server runs for every chat, session and bot is installed.</summary>
    internal sealed class CliCheck(IOptions<FuseraftCliOptions> cli, ILogger<CliCheck> log) : IHealthCheck
    {
        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
        {
            if (Find(cli.Value.Effective) is not null) return Task.FromResult(HealthCheckResult.Healthy());
            log.LogError("Readiness: the fuseraft CLI '{Binary}' isn't installed or isn't on PATH (Fuseraft:Binary).", cli.Value.Effective);
            return Task.FromResult(HealthCheckResult.Unhealthy());
        }
    }

    /// <summary>
    /// The path of <paramref name="binary"/>, looked up on PATH (with PATHEXT on Windows) unless it's a path, then in
    /// the folders fuseraft's installers use, which a service's PATH usually lacks.
    /// </summary>
    internal static string? Find(string binary, string? path = null, string? home = null)
    {
        if (binary.Contains('/') || binary.Contains('\\')) return File.Exists(binary) ? Path.GetFullPath(binary) : null;
        string[] exts = OperatingSystem.IsWindows()
            ? ["", .. (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';', StringSplitOptions.RemoveEmptyEntries)]
            : [""];
        var dirs = (path ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(InstallerFolders(home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        foreach (var dir in dirs)
            foreach (var ext in exts)
                if (Path.Combine(dir, binary + ext) is var candidate && File.Exists(candidate)) return candidate;
        return null;
    }

    private static IEnumerable<string> InstallerFolders(string home)
    {
        if (OperatingSystem.IsWindows())
        {
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "fuseraft", "bin");
            yield break;
        }
        if (!string.IsNullOrEmpty(home)) yield return Path.Combine(home, ".local", "bin");
        yield return "/usr/local/bin";
    }

    /// <summary>
    /// <c>fuseraft-web healthcheck [url]</c>: exits 0 when the server on this machine is ready, 1 when it isn't. For
    /// a container HEALTHCHECK, where there's no curl. The default URL is <c>/readyz</c> on the first port in
    /// ASPNETCORE_HTTP_PORTS (5000 without it).
    /// </summary>
    public static async Task<int> RunProbeAsync(string[] args, TextWriter output)
    {
        var port = (Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS") ?? "5000").Split([';', ','])[0].Trim();
        var url  = args is [var given, ..] ? given : $"http://127.0.0.1:{port}{ReadyPath}";
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            using var response = await http.GetAsync(url);
            var body = (await response.Content.ReadAsStringAsync()).Trim();
            output.WriteLine($"{url}: {(int)response.StatusCode} {body}");
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException or InvalidOperationException)
        {
            output.WriteLine($"{url}: {ex.Message}");
            return 1;
        }
    }
}
