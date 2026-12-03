using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Webhooks;

namespace fuseraft.Web.Services.Sandbox;

/// <summary>
/// The only way out of a sandbox: an HTTP CONNECT proxy on a Unix socket that each sandbox forwards its loopback
/// proxy port to. It tunnels HTTPS to <see cref="SandboxOptions.Hosts"/> on port 443, and never to this machine or a
/// private network, whatever a name resolves to. Plain HTTP and every other host are refused with a reason.
/// </summary>
public sealed class EgressProxy(IOptions<SandboxOptions> options, ILogger<EgressProxy> logger) : BackgroundService
{
    private const int MaxHeader      = 8 * 1024;
    private const int MaxConnections = 256;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);

    private readonly SemaphoreSlim _slots = new(MaxConnections, MaxConnections);

    /// <summary>Resolves a host; tests replace it.</summary>
    internal Func<string, CancellationToken, Task<IPAddress[]>> Resolve { get; init; } = Dns.GetHostAddressesAsync;

    /// <summary>Opens the upstream connection; tests replace it.</summary>
    internal Func<IPAddress[], int, CancellationToken, Task<Stream>> Connect { get; init; } = ConnectTcpAsync;

    /// <summary>Where it listens; null for <see cref="Sandbox.EgressDirectory"/>.</summary>
    internal string? SocketPath { get; init; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled || OperatingSystem.IsWindows()) return;

        var path = SocketPath ?? Path.Combine(Sandbox.EgressDirectory, Sandbox.EgressSocketName);
        var dir  = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.Delete(path);

        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(64);
        logger.LogInformation("Sandbox egress proxy listening on {Socket}; allowed hosts: {Hosts}",
            path, string.Join(", ", options.Value.Hosts));

        while (!stoppingToken.IsCancellationRequested)
        {
            Socket client;
            try { client = await listener.AcceptAsync(stoppingToken); }
            catch (OperationCanceledException) { break; }
            catch (SocketException ex) { logger.LogWarning(ex, "Egress proxy accept failed"); continue; }

            if (!await _slots.WaitAsync(0, stoppingToken))
            {
                client.Dispose();
                continue;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    await using var stream = new NetworkStream(client, ownsSocket: true);
                    await HandleAsync(stream, stoppingToken);
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
                catch (Exception ex) { logger.LogWarning(ex, "Egress proxy connection failed"); }
                finally { _slots.Release(); }
            }, CancellationToken.None);
        }
    }

    /// <summary>Serves one client connection: one CONNECT, then the tunnel until either side closes.</summary>
    internal async Task HandleAsync(Stream client, CancellationToken ct)
    {
        var head = await ReadHeadAsync(client, ct);
        if (head is null) return;

        var (target, problem) = Parse(head);
        if (problem is not null)
        {
            await RefuseAsync(client, 400, problem, ct);
            return;
        }
        var (host, port) = target!.Value;

        if (port != 443 || !options.Value.IsAllowedHost(host))
        {
            logger.LogInformation("Sandbox egress refused: {Host}:{Port}", host, port);
            await RefuseAsync(client, 403,
                $"{host}:{port} isn't on this server's allowed list. Only HTTPS to allowed hosts is reachable from here; " +
                "an admin can add hosts in Fuseraft:Sandbox:AllowedHosts.", ct);
            return;
        }

        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Resolve(host, ct);
        }
        catch (SocketException)
        {
            await RefuseAsync(client, 502, $"{host} doesn't resolve.", ct);
            return;
        }
        var usable = addresses.Where(a => !WebhookAddress.IsBlocked(a)).ToArray();
        if (usable.Length == 0)
        {
            logger.LogWarning("Sandbox egress refused: {Host} resolves only to private addresses", host);
            await RefuseAsync(client, 403, $"{host} resolves to a private address, which sandboxes can't reach.", ct);
            return;
        }

        Stream upstream;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ConnectTimeout);
            upstream = await Connect(usable, port, timeout.Token);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or IOException)
        {
            await RefuseAsync(client, 502, $"Couldn't connect to {host}:{port}.", ct);
            return;
        }

        await using (upstream)
        {
            await client.WriteAsync("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray(), ct);
            await client.FlushAsync(ct);
            using var done = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var up   = PumpAsync(client, upstream, done.Token);
            var down = PumpAsync(upstream, client, done.Token);
            await Task.WhenAny(up, down);
            await done.CancelAsync();
            try { await Task.WhenAll(up, down); } catch { }
        }
    }

    /// <summary>The target of a <c>CONNECT host:port</c> request head, or why it can't be served.</summary>
    internal static ((string Host, int Port)? Target, string? Problem) Parse(string head)
    {
        var line  = head.Split("\r\n", 2)[0];
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
            return (null, "Not an HTTP proxy request.");
        if (!parts[0].Equals("CONNECT", StringComparison.Ordinal))
            return (null, "Only HTTPS is reachable from a sandbox; plain HTTP requests are refused.");

        var authority = parts[1];
        var colon = authority.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(authority[(colon + 1)..], out var port) || port is < 1 or > 65535)
            return (null, "CONNECT needs host:port.");
        var host = authority[..colon].Trim('[', ']');
        if (host.Length == 0 || host.Any(c => char.IsWhiteSpace(c) || c == '/' || c == '@'))
            return (null, "CONNECT needs host:port.");
        return ((host, port), null);
    }

    private static async Task<string?> ReadHeadAsync(Stream client, CancellationToken ct)
    {
        var buffer = new byte[MaxHeader];
        var length = 0;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        // One byte at a time, so nothing after the head (the TLS hello) is consumed before the tunnel opens.
        while (length < buffer.Length)
        {
            var read = await client.ReadAsync(buffer.AsMemory(length, 1), timeout.Token);
            if (read == 0) return null;
            length++;
            if (length >= 4 && buffer[length - 4] == '\r' && buffer[length - 3] == '\n' && buffer[length - 2] == '\r' && buffer[length - 1] == '\n')
                return Encoding.ASCII.GetString(buffer, 0, length);
        }
        return null;
    }

    private static async Task RefuseAsync(Stream client, int status, string reason, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(reason + "\n");
        var text = status switch { 400 => "Bad Request", 403 => "Forbidden", _ => "Bad Gateway" };
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status} {text}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await client.WriteAsync(head, ct);
        await client.WriteAsync(body, ct);
        await client.FlushAsync(ct);
    }

    private static async Task PumpAsync(Stream from, Stream to, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await from.ReadAsync(buffer, ct)) > 0)
        {
            await to.WriteAsync(buffer.AsMemory(0, read), ct);
            await to.FlushAsync(ct);
        }
    }

    private static async Task<Stream> ConnectTcpAsync(IPAddress[] addresses, int port, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
