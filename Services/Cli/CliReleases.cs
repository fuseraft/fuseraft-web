using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace fuseraft.Web.Services.Cli;

/// <summary>A published fuseraft CLI release and the files it offers, by name.</summary>
public sealed record CliRelease(Version Version, DateTimeOffset Published, string? NotesUrl, IReadOnlyDictionary<string, Uri> Assets)
{
    public string Tag => $"v{Version}";

    /// <summary>This release's archive for <paramref name="rid"/>: <c>fuseraft-1.55.2-linux-x64.tar.gz</c>, or <c>.zip</c> on Windows.</summary>
    public static string ArchiveName(Version version, string rid) =>
        $"fuseraft-{version}-{rid}{(rid.StartsWith("win", StringComparison.Ordinal) ? ".zip" : ".tar.gz")}";
}

/// <summary>Where CLI releases come from: GitHub, or a mirror of it, in production; files on disk in tests.</summary>
public interface ICliReleaseSource
{
    /// <summary>Published releases, newest first; drafts and prereleases are left out.</summary>
    Task<IReadOnlyList<CliRelease>> ListAsync(CancellationToken ct = default);

    /// <summary>Saves <paramref name="url"/> to <paramref name="path"/>, refusing more than <paramref name="maxBytes"/>.</summary>
    Task DownloadAsync(Uri url, string path, long maxBytes, CancellationToken ct = default);
}

/// <summary>The GitHub releases API (<see cref="CliUpdateOptions.ReleasesUrl"/>), asked at most once an hour.</summary>
public sealed class GitHubCliReleases(IOptions<CliUpdateOptions> options) : ICliReleaseSource
{
    private static readonly TimeSpan ListTtl = TimeSpan.FromHours(1);
    private readonly HttpClient _http = Client();
    private (IReadOnlyList<CliRelease> Items, DateTimeOffset At)? _cached;

    private static HttpClient Client()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("fuseraft-web");
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return http;
    }

    public async Task<IReadOnlyList<CliRelease>> ListAsync(CancellationToken ct = default)
    {
        if (_cached is { } c && DateTimeOffset.UtcNow - c.At < ListTtl) return c.Items;
        string json;
        try { json = await _http.GetStringAsync(options.Value.ReleasesUrl, ct); }
        catch (HttpRequestException ex)
        {
            throw new CliUpdateException($"Couldn't list fuseraft releases from {Host(options.Value.ReleasesUrl)}: {ex.Message}");
        }
        var items = Parse(json);
        _cached = (items, DateTimeOffset.UtcNow);
        return items;
    }

    internal static IReadOnlyList<CliRelease> Parse(string json)
    {
        var list = new List<CliRelease>();
        using var doc = JsonDocument.Parse(json);
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            if (Bool(r, "draft") || Bool(r, "prerelease")) continue;
            if (r.GetProperty("tag_name").GetString() is not { } tag || !tag.StartsWith('v')
                || !Version.TryParse(tag[1..], out var version) || version.Build < 0) continue;
            var assets = new Dictionary<string, Uri>();
            if (r.TryGetProperty("assets", out var a))
                foreach (var asset in a.EnumerateArray())
                    if (asset.GetProperty("name").GetString() is { } name
                        && Uri.TryCreate(asset.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out var url)
                        && url.Scheme == Uri.UriSchemeHttps)
                        assets[name] = url;
            var published = r.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String
                ? DateTimeOffset.Parse(p.GetString()!) : DateTimeOffset.MinValue;
            var notes = r.TryGetProperty("html_url", out var h) ? h.GetString() : null;
            list.Add(new(version, published, notes, assets));
        }
        return [.. list.OrderByDescending(r => r.Version)];
    }

    public async Task DownloadAsync(Uri url, string path, long maxBytes, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > maxBytes)
                throw new CliUpdateException($"{Path.GetFileName(url.LocalPath)} is larger than {maxBytes / (1024 * 1024)} MB.");
            await using var source = await response.Content.ReadAsStreamAsync(ct);
            await using var target = File.Create(path);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                total += read;
                if (total > maxBytes) throw new CliUpdateException($"{Path.GetFileName(url.LocalPath)} is larger than {maxBytes / (1024 * 1024)} MB.");
                await target.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
        catch (HttpRequestException ex)
        {
            throw new CliUpdateException($"Couldn't download {Path.GetFileName(url.LocalPath)}: {ex.Message}");
        }
    }

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;

    /// <summary>The platform name CLI archives use for this machine: <c>linux-x64</c>, <c>osx-arm64</c>, <c>win-x64</c>.</summary>
    public static string? CurrentRid()
    {
        var os = OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "osx" : OperatingSystem.IsWindows() ? "win" : null;
        var arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64   => "x64",
            Architecture.Arm64 => "arm64",
            _                  => null,
        };
        return os is null || arch is null ? null : $"{os}-{arch}";
    }
}
