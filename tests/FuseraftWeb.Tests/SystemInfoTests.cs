using Microsoft.Extensions.Options;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public class SystemInfoTests
{
    private sealed class CountingInfo(Dictionary<string, string>? env = null)
        : SystemInfo(Options.Create(new FuseraftCliOptions()), Options.Create(new WebOptions()), k => env?.GetValueOrDefault(k))
    {
        public int Reads { get; private set; }

        protected override Task<CliInfo> ReadCliAsync()
        {
            Reads++;
            return Task.FromResult(new CliInfo("/usr/local/bin/fuseraft", new Version(1, 55, Reads), null));
        }
    }

    [Theory]
    [InlineData("0.23.6+2338a6993b8a028f", "0.23.6", "2338a69")]
    [InlineData("fuseraft 1.55.2+abc", "1.55.2", "abc")]
    [InlineData("0.23.6", "0.23.6", null)]
    [InlineData("0.23.6+", "0.23.6", null)]
    public void SplitVersion_SeparatesReleaseAndShortCommit(string text, string version, string? commit)
    {
        Assert.Equal((version, commit), SystemInfo.SplitVersion(text));
    }

    [Fact]
    public void Parse_ReadsTheCliVersionLine()
    {
        var info = SystemInfo.Parse("/bin/fuseraft", "fuseraft 1.49.1+2338a6993b8a028f17dda8c3e2e8c1b8124b1098\n");

        Assert.Equal(new Version(1, 49, 1), info.Version);
        Assert.Equal("2338a69", info.Commit);
        Assert.Equal("/bin/fuseraft", info.Path);
    }

    [Fact]
    public void Parse_UnreadableOutput_KeepsThePath()
    {
        var info = SystemInfo.Parse("/bin/fuseraft", "");

        Assert.Null(info.Version);
        Assert.Equal("/bin/fuseraft", info.Path);
    }

    [Fact]
    public void WebVersion_IsTheStampedRelease()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+", SystemInfo.WebVersion);
        Assert.DoesNotContain("+", SystemInfo.WebVersion);
    }

    [Theory]
    [InlineData("DOTNET_RUNNING_IN_CONTAINER", "true", InstallKind.Container)]
    [InlineData("INVOCATION_ID", "0b6e8d", InstallKind.Service)]
    [InlineData("SOMETHING_ELSE", "1", InstallKind.Other)]
    public void Install_IsToldFromTheEnvironment(string name, string value, InstallKind expected)
    {
        Assert.Equal(expected, new CountingInfo(new() { [name] = value }).Install);
    }

    [Fact]
    public void Install_ContainerWinsOverSystemd()
    {
        var info = new CountingInfo(new() { ["DOTNET_RUNNING_IN_CONTAINER"] = "true", ["INVOCATION_ID"] = "x" });

        Assert.Equal(InstallKind.Container, info.Install);
    }

    [Fact]
    public async Task CliAsync_AsksOnce_UntilRefreshed()
    {
        var info = new CountingInfo();

        await info.CliAsync();
        var cached = await info.CliAsync();
        var refreshed = await info.CliAsync(refresh: true);

        Assert.Equal(new Version(1, 55, 1), cached.Version);
        Assert.Equal(new Version(1, 55, 2), refreshed.Version);
        Assert.Equal(2, info.Reads);
    }

    [Fact]
    public async Task CliAsync_ConcurrentCallers_ShareOneRead()
    {
        var info = new CountingInfo();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => info.CliAsync()));

        Assert.Equal(1, info.Reads);
    }
}
