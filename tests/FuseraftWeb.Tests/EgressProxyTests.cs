using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Sandbox;

namespace FuseraftWeb.Tests;

/// <summary>The proxy over a real Unix socket, with name lookups and upstream connections faked.</summary>
public sealed class EgressProxyTests : IAsyncLifetime
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fwe").FullName;
    private string _socket => Path.Combine(_dir, "p.sock");
    private readonly CancellationTokenSource _stop = new();
    private readonly List<(IPAddress[] Addresses, int Port)> _connects = [];
    private IPAddress[] _resolves = [IPAddress.Parse("140.82.112.3")];
    private EgressProxy? _proxy;

    // The proxy is for Linux sandboxes; it doesn't listen on Windows.
    private static bool Unsupported => OperatingSystem.IsWindows();

    public async Task InitializeAsync()
    {
        if (Unsupported) return;
        _proxy = new EgressProxy(Options.Create(new SandboxOptions { Enabled = true, AllowedHosts = ["*.example.org"] }),
            NullLogger<EgressProxy>.Instance)
        {
            SocketPath = _socket,
            Resolve    = (_, _) => Task.FromResult(_resolves),
            Connect    = (addresses, port, _) =>
            {
                _connects.Add((addresses, port));
                return Task.FromResult<Stream>(new EchoStream());
            },
        };
        await _proxy.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => File.Exists(_socket), "the proxy to listen");
    }

    public async Task DisposeAsync()
    {
        await _stop.CancelAsync();
        if (_proxy is not null) await _proxy.StopAsync(CancellationToken.None);
        Directory.Delete(_dir, recursive: true);
    }

    /// <summary>A refusal in full: the proxy closes the connection after it.</summary>
    private async Task<string> RefusalAsync(string head)
    {
        var (_, stream) = await RequestAsync(head, readOnce: false);
        await using (stream)
        {
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    private async Task<(string Response, NetworkStream Stream)> RequestAsync(string head, bool readOnce = true)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(_socket));
        var stream = new NetworkStream(socket, ownsSocket: true);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
        if (!readOnce) return ("", stream);
        var buffer = new byte[4096];
        var read = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        return (Encoding.UTF8.GetString(buffer, 0, read), stream);
    }

    [Fact]
    public async Task AllowedHost_IsTunnelled()
    {
        if (Unsupported) return;
        var (response, stream) = await RequestAsync("CONNECT github.com:443 HTTP/1.1\r\nHost: github.com:443\r\n\r\n");
        await using var _ = stream;

        Assert.StartsWith("HTTP/1.1 200", response);
        await stream.WriteAsync("hello"u8.ToArray());
        var buffer = new byte[5];
        await stream.ReadExactlyAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("hello", Encoding.ASCII.GetString(buffer));
        Assert.Equal(443, Assert.Single(_connects).Port);
    }

    [Fact]
    public async Task AWildcardAllowsSubdomains()
    {
        if (Unsupported) return;
        var (response, stream) = await RequestAsync("CONNECT api.example.org:443 HTTP/1.1\r\n\r\n");
        await stream.DisposeAsync();
        Assert.StartsWith("HTTP/1.1 200", response);
    }

    [Theory]
    [InlineData("CONNECT evil.example.com:443 HTTP/1.1\r\n\r\n", "403", "allowed list")]
    [InlineData("CONNECT github.com:22 HTTP/1.1\r\n\r\n", "403", "allowed list")]
    [InlineData("GET http://github.com/ HTTP/1.1\r\nHost: github.com\r\n\r\n", "400", "Only HTTPS")]
    [InlineData("CONNECT github.com HTTP/1.1\r\n\r\n", "400", "host:port")]
    public async Task OtherRequests_AreRefusedWithAReason(string head, string status, string reason)
    {
        if (Unsupported) return;
        var response = await RefusalAsync(head);

        Assert.StartsWith($"HTTP/1.1 {status}", response);
        Assert.Contains(reason, response);
        Assert.Empty(_connects);
    }

    [Theory]
    [InlineData("10.0.0.5")]
    [InlineData("169.254.169.254")]
    [InlineData("127.0.0.1")]
    public async Task AnAllowedNameThatResolvesPrivately_IsRefused(string address)
    {
        if (Unsupported) return;
        _resolves = [IPAddress.Parse(address)];

        var response = await RefusalAsync("CONNECT github.com:443 HTTP/1.1\r\n\r\n");

        Assert.StartsWith("HTTP/1.1 403", response);
        Assert.Contains("private address", response);
        Assert.Empty(_connects);
    }

    [Fact]
    public async Task OnlyPublicAddresses_AreConnectedTo()
    {
        if (Unsupported) return;
        _resolves = [IPAddress.Parse("10.0.0.5"), IPAddress.Parse("140.82.112.3")];

        var (_, stream) = await RequestAsync("CONNECT github.com:443 HTTP/1.1\r\n\r\n");
        await stream.DisposeAsync();

        Assert.Equal([IPAddress.Parse("140.82.112.3")], Assert.Single(_connects).Addresses);
    }

    [Theory]
    [InlineData("CONNECT [2606:4700::1]:443 HTTP/1.1", "2606:4700::1", 443)]
    [InlineData("CONNECT api.openai.com:443 HTTP/1.0", "api.openai.com", 443)]
    public void Parse_ReadsTheTarget(string line, string host, int port)
    {
        var (target, problem) = EgressProxy.Parse(line + "\r\n\r\n");
        Assert.Null(problem);
        Assert.Equal((host, port), target);
    }

    /// <summary>An upstream that sends back whatever it's sent.</summary>
    private sealed class EchoStream : Stream
    {
        private readonly System.Threading.Channels.Channel<byte[]> _data = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
        private byte[] _pending = [];
        private int _offset;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_offset >= _pending.Length)
            {
                if (!await _data.Reader.WaitToReadAsync(ct)) return 0;
                _pending = await _data.Reader.ReadAsync(ct);
                _offset  = 0;
            }
            var n = Math.Min(buffer.Length, _pending.Length - _offset);
            _pending.AsMemory(_offset, n).CopyTo(buffer);
            _offset += n;
            return n;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) =>
            _data.Writer.WriteAsync(buffer.ToArray(), ct);

        protected override void Dispose(bool disposing) => _data.Writer.TryComplete();

        public override bool CanRead  => true;
        public override bool CanWrite => true;
        public override bool CanSeek  => false;
        public override long Length   => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
