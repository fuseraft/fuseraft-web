using System.Net.Http.Headers;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Cli;

namespace fuseraft.Web.Services;

/// <summary><c>Fuseraft:Updates</c>: whether this server looks for newer fuseraft Command releases, and where.</summary>
public sealed class WebUpdateOptions
{
    /// <summary>Look for newer releases and tell admins. Off for servers that mustn't call out, or that are upgraded some other way.</summary>
    public bool Check { get; set; } = true;

    public string ReleasesUrl { get; set; } = "https://api.github.com/repos/fuseraft/fuseraft-web/releases?per_page=10";
}

/// <summary>The newest published release, and whether it's newer than this server; <see cref="Error"/> when the last check failed.</summary>
public sealed record WebUpdateStatus(Version? Latest, string? NotesUrl, DateTimeOffset Checked, string? Error)
{
    public bool Newer => Latest is { } latest && WebUpdates.Current is { } current && latest > current;
}

/// <summary>
/// Looks for newer fuseraft Command releases: shortly after startup, then twice a day. It only tells admins; it never
/// downloads or replaces the server, which is upgraded the way it was installed.
/// </summary>
public class WebUpdates(IOptions<WebUpdateOptions> options, ILogger<WebUpdates> log)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromHours(12);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(1);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HttpClient _http = Client();

    public event Action? Changed;

    public bool Enabled => options.Value.Check;

    /// <summary>The last check's result, without checking; null before the first one.</summary>
    public WebUpdateStatus? Last { get; private set; }

    /// <summary>This server's version, or null for a build without one (a development build).</summary>
    public static Version? Current { get; } =
        Version.TryParse(SystemInfo.WebVersion, out var v) && v.Build >= 0 && v > new Version(0, 0, 0) ? v : null;

    private static HttpClient Client()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("fuseraft-web");
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return http;
    }

    /// <summary>Checks, unless the last check is recent enough; <paramref name="force"/> checks anyway. Null when checks are off.</summary>
    public async Task<WebUpdateStatus?> CheckAsync(bool force = false, CancellationToken ct = default)
    {
        if (!Enabled) return null;
        await _gate.WaitAsync(ct);
        try
        {
            if (!force && Last is { } last && DateTimeOffset.UtcNow - last.Checked < (last.Error is null ? Fresh : RetryAfterFailure))
                return last;
            WebUpdateStatus status;
            try
            {
                var newest = GitHubCliReleases.Parse(await FetchAsync(ct)).FirstOrDefault();
                status = new(newest?.Version, newest?.NotesUrl, DateTimeOffset.UtcNow, null);
                if (status.Newer) log.LogInformation("fuseraft Command {Latest} is out; this server runs {Current}.", status.Latest, Current);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
                                           or InvalidOperationException or KeyNotFoundException && !ct.IsCancellationRequested)
            {
                status = new(Last?.Latest, Last?.NotesUrl, DateTimeOffset.UtcNow, $"Couldn't check for releases: {ex.Message}");
                log.LogWarning("Couldn't check for fuseraft Command releases: {Error}", ex.Message);
            }
            var changed = Last?.Latest != status.Latest || Last?.Error != status.Error;
            Last = status;
            if (changed) Changed?.Invoke();
            return status;
        }
        finally { _gate.Release(); }
    }

    /// <summary>The releases API's answer; tests return their own.</summary>
    protected virtual Task<string> FetchAsync(CancellationToken ct) => _http.GetStringAsync(options.Value.ReleasesUrl, ct);
}

/// <summary>Runs <see cref="WebUpdates"/>' check a minute after startup and then every 12 hours.</summary>
public sealed class WebUpdateTicker(WebUpdates updates) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!updates.Enabled) return;
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromHours(12));
            do await updates.CheckAsync(force: true, stoppingToken);
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}
