using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using fuseraft.Web.Models;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Daemons;

/// <summary>One machine's bots, or why they couldn't be read.</summary>
public sealed record MachineBots(DaemonConnection Daemon, WireMachineBots? Bots, string? Error);

/// <summary>
/// The bots on other machines: each connected <c>fuseraft bot serve</c> daemon a person may use, over its HTTP API
/// (<c>GET /bots</c>, <c>POST /bots/{name}/inbox/{id}</c>, <c>POST /bots/{name}/wake</c>), with the same token and
/// certificate pin as its attach connection.
/// </summary>
public sealed class DaemonBots(DaemonService daemons, ILogger<DaemonBots> logger) : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, HttpClient> _clients = new();

    public async Task<List<MachineBots>> ListAsync(WebUser user, CancellationToken ct = default)
    {
        var connected = daemons.For(user).Where(d => d.State == DaemonState.Connected && d.BotsOnly).ToList();
        return [.. await Task.WhenAll(connected.Select(async d =>
        {
            try
            {
                using var response = await Client(d.Endpoint).GetAsync(BaseUrl(d.Endpoint.Url) + "/bots", ct);
                if (!response.IsSuccessStatusCode) return new MachineBots(d, null, await ErrorAsync(response));
                return new MachineBots(d, await response.Content.ReadFromJsonAsync<WireMachineBots>(Json, ct), null);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                logger.LogDebug(ex, "Reading the bots on {Daemon} failed", d.Endpoint.Name);
                return new MachineBots(d, null, ex is TaskCanceledException ? "It didn't answer in time." : ex.Message);
            }
        }))];
    }

    /// <summary><paramref name="action"/> is approve, deny or answer.</summary>
    public Task ResolveAsync(WebUser user, Guid daemon, string bot, string id, string action, string? text, bool always) =>
        PostAsync(user, daemon, $"/bots/{Uri.EscapeDataString(bot)}/inbox/{Uri.EscapeDataString(id)}",
            new { action, text = string.IsNullOrWhiteSpace(text) ? null : text.Trim(), always, by = $"{user.UserName} (fuseraft-web)" });

    /// <summary>A bot's audit log there and its check, against <paramref name="expect"/>, a head seen earlier, when given.</summary>
    public async Task<WireBotAudit> AuditAsync(WebUser user, Guid daemon, string bot, string? expect, CancellationToken ct = default)
    {
        var d = daemons.Get(daemon);
        if (d is null || !d.Endpoint.Allows(user)) throw new InvalidOperationException("That daemon isn't one you can use.");
        var url = $"{BaseUrl(d.Endpoint.Url)}/bots/{Uri.EscapeDataString(bot)}/audit" +
                  (expect is { Length: > 0 } ? $"?expect={Uri.EscapeDataString(expect)}" : "");
        using var response = await Client(d.Endpoint).GetAsync(url, ct);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException(await ErrorAsync(response));
        return await response.Content.ReadFromJsonAsync<WireBotAudit>(Json, ct) ?? new WireBotAudit();
    }

    /// <summary>Starts a wake there; it shows on the next read.</summary>
    public Task WakeAsync(WebUser user, Guid daemon, string bot, string? message) =>
        PostAsync(user, daemon, $"/bots/{Uri.EscapeDataString(bot)}/wake",
            new { message = string.IsNullOrWhiteSpace(message) ? null : message.Trim() });

    private async Task PostAsync(WebUser user, Guid id, string path, object body)
    {
        var d = daemons.Get(id);
        if (d is null || !d.Endpoint.Allows(user)) throw new InvalidOperationException("That daemon isn't one you can use.");
        using var response = await Client(d.Endpoint).PostAsJsonAsync(BaseUrl(d.Endpoint.Url) + path, body, Json);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException(await ErrorAsync(response));
    }

    /// <summary><c>ws://host:port/attach</c> → <c>http://host:port</c>; <c>wss</c> → <c>https</c>.</summary>
    public static string BaseUrl(string attachUrl)
    {
        var b = new UriBuilder(attachUrl) { Scheme = attachUrl.StartsWith("wss:", StringComparison.OrdinalIgnoreCase) ? "https" : "http" };
        b.Port = new Uri(attachUrl).Port;
        var path = b.Path.TrimEnd('/');
        if (path.EndsWith("/attach", StringComparison.Ordinal)) path = path[..^"/attach".Length];
        b.Path = path;
        return b.Uri.ToString().TrimEnd('/');
    }

    // One client per daemon setting, so a changed token or pin gets a fresh one.
    private HttpClient Client(DaemonEndpoint endpoint) =>
        _clients.GetOrAdd($"{endpoint.Url}\n{endpoint.Token}\n{endpoint.CertificateSha256}", _ =>
        {
            var handler = new HttpClientHandler();
            if (WebSocketDaemonTransport.NormalizeFingerprint(endpoint.CertificateSha256) is { } pinned)
                handler.ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
                    cert is not null && Convert.ToHexString(SHA256.HashData(cert.RawData)) == pinned;
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            if (!string.IsNullOrEmpty(endpoint.Token))
                client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", endpoint.Token);
            return client;
        });

    private static async Task<string> ErrorAsync(HttpResponseMessage response)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String) return e.GetString()!;
        }
        catch (JsonException) { }
        return $"The daemon answered {(int)response.StatusCode} {response.ReasonPhrase}.";
    }

    public void Dispose()
    {
        foreach (var c in _clients.Values) c.Dispose();
    }
}
