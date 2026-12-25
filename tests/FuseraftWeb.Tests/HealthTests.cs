using fuseraft.Web.Services;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Users;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FuseraftWeb.Tests;

public sealed class HealthTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fw-health").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static Task<HealthCheckResult> Run(IHealthCheck check) => check.CheckHealthAsync(new HealthCheckContext());

    [Fact]
    public async Task A_writable_data_directory_is_ready_and_leaves_nothing_behind()
    {
        var check = new Health.DataDirectoryCheck(Options.Create(new WebOptions { DataDirectory = _dir }), NullLogger<Health.DataDirectoryCheck>.Instance);

        Assert.Equal(HealthStatus.Healthy, (await Run(check)).Status);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));
    }

    [Fact]
    public async Task A_missing_data_directory_is_not_ready()
    {
        var check = new Health.DataDirectoryCheck(Options.Create(new WebOptions { DataDirectory = Path.Combine(_dir, "gone", "deeper") }),
            NullLogger<Health.DataDirectoryCheck>.Instance);

        Assert.Equal(HealthStatus.Unhealthy, (await Run(check)).Status);
    }

    [Fact]
    public async Task The_CLI_check_finds_a_binary_by_path_and_fails_one_that_is_not_there()
    {
        var binary = Path.Combine(_dir, "fuseraft");
        File.WriteAllText(binary, "");

        Assert.Equal(HealthStatus.Healthy,
            (await Run(new Health.CliCheck(Options.Create(new FuseraftCliOptions { Binary = binary }), NullLogger<Health.CliCheck>.Instance))).Status);
        Assert.Equal(HealthStatus.Unhealthy,
            (await Run(new Health.CliCheck(Options.Create(new FuseraftCliOptions { Binary = "fuseraft-not-installed-anywhere" }),
                NullLogger<Health.CliCheck>.Instance))).Status);
    }

    [Fact]
    public async Task The_probe_fails_when_nothing_answers()
    {
        var output = new StringWriter();

        Assert.Equal(1, await Health.RunProbeAsync(["http://127.0.0.1:1/readyz"], output));
        Assert.Contains("127.0.0.1:1/readyz", output.ToString());
    }
    [Fact]
    public void A_bare_name_missing_from_PATH_is_found_in_the_installers_home_folder()
    {
        if (OperatingSystem.IsWindows()) return;
        var bin = Directory.CreateDirectory(Path.Combine(_dir, ".local", "bin")).FullName;
        var binary = Path.Combine(bin, "fuseraft-test-only");
        File.WriteAllText(binary, "");

        Assert.Equal(binary, Health.Find("fuseraft-test-only", path: "/nonexistent", home: _dir));
        Assert.Null(Health.Find("fuseraft-test-only", path: "/nonexistent", home: Path.Combine(_dir, "other")));
    }

    [Fact]
    public void PATH_wins_over_the_installers_folder()
    {
        if (OperatingSystem.IsWindows()) return;
        var onPath = Directory.CreateDirectory(Path.Combine(_dir, "onpath")).FullName;
        var bin = Directory.CreateDirectory(Path.Combine(_dir, ".local", "bin")).FullName;
        File.WriteAllText(Path.Combine(onPath, "fuseraft-test-only"), "");
        File.WriteAllText(Path.Combine(bin, "fuseraft-test-only"), "");

        Assert.Equal(Path.Combine(onPath, "fuseraft-test-only"), Health.Find("fuseraft-test-only", path: onPath, home: _dir));
    }
}
