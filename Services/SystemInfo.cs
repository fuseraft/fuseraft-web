using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services;

/// <summary>How this server was started, as far as it can tell.</summary>
public enum InstallKind { Container, Service, Other }

/// <summary>The CLI the server runs, as <c>fuseraft --version</c> reported it.</summary>
/// <param name="Path">The executable's full path; null when it isn't installed.</param>
/// <param name="Version">Its release; null when it isn't installed or printed nothing readable.</param>
/// <param name="Commit">The commit after the <c>+</c> in its version line, shortened; null when it printed none.</param>
public sealed record CliInfo(string? Path, Version? Version, string? Commit)
{
    /// <summary>The configured or managed executable this was asked of, before it was looked up on PATH.</summary>
    public string? Binary { get; init; }
}

/// <summary>What the System page and the sidebar's version line show: this server's release, its CLI's and where it runs.</summary>
public class SystemInfo(IOptions<FuseraftCliOptions> cli, IOptions<WebOptions> web, Func<string, string?>? environment = null)
{
    private static readonly TimeSpan CliTtl = TimeSpan.FromMinutes(5);
    private readonly Func<string, string?> _env = environment ?? Environment.GetEnvironmentVariable;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (CliInfo Info, DateTimeOffset At)? _cli;

    /// <summary>This server's release, without the commit: <c>0.23.6</c>.</summary>
    public static string WebVersion { get; } = SplitVersion(InfoCommand.Version).Version;

    /// <summary>The commit this server was built from, shortened; null when the build wasn't stamped with one.</summary>
    public static string? WebCommit { get; } = SplitVersion(InfoCommand.Version).Commit;

    public static string Runtime => $"{RuntimeInformation.FrameworkDescription} · {RuntimeInformation.OSDescription} · {RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";

    public static DateTimeOffset Started { get; } = new(Process.GetCurrentProcess().StartTime);

    public string DataDirectory => web.Value.ResolvedDataDirectory;

    /// <summary>
    /// A container when .NET's container images say so, a systemd service when systemd started this process, else other.
    /// </summary>
    public InstallKind Install =>
        _env("DOTNET_RUNNING_IN_CONTAINER") is "true" ? InstallKind.Container
        : !string.IsNullOrEmpty(_env("INVOCATION_ID")) ? InstallKind.Service
        : InstallKind.Other;

    /// <summary>The CLI's path and version, asked of it at most every five minutes; <paramref name="refresh"/> asks now.</summary>
    public async Task<CliInfo> CliAsync(bool refresh = false)
    {
        if (!refresh && Fresh(_cli) is { } c) return c;
        await _gate.WaitAsync();
        try
        {
            if (!refresh && Fresh(_cli) is { } again) return again;
            var binary = cli.Value.Effective;
            var info = await ReadCliAsync() with { Binary = binary };
            _cli = (info, DateTimeOffset.UtcNow);
            return info;
        }
        finally { _gate.Release(); }
    }

    /// <summary>The cached answer, unless it's old or about another binary than the one in use now.</summary>
    private CliInfo? Fresh((CliInfo Info, DateTimeOffset At)? cached) =>
        cached is { } c && DateTimeOffset.UtcNow - c.At < CliTtl && c.Info.Binary == cli.Value.Effective ? c.Info : null;

    /// <summary>Runs the CLI for its version line; overridden in tests.</summary>
    protected virtual async Task<CliInfo> ReadCliAsync()
    {
        if (Health.Find(cli.Value.Effective) is not { } path) return new(null, null, null);
        try
        {
            using var p = Process.Start(new ProcessStartInfo(path, "--version")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            })!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var output = await p.StandardOutput.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            return Parse(path, output);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or OperationCanceledException or IOException)
        {
            return new(path, null, null);
        }
    }

    /// <summary>Reads a <c>fuseraft 1.55.2+&lt;commit&gt;</c> line.</summary>
    internal static CliInfo Parse(string path, string output)
    {
        var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        var (_, commit) = SplitVersion(line);
        return new(path, FuseraftCli.ParseVersion(line), commit);
    }

    /// <summary>Splits <c>0.23.6+abcdef…</c> into the release and a 7-character commit.</summary>
    internal static (string Version, string? Commit) SplitVersion(string informational)
    {
        var plus = informational.IndexOf('+');
        if (plus < 0) return (informational.Trim(), null);
        var version = informational[..plus].Trim();
        if (version.LastIndexOf(' ') is var space and >= 0) version = version[(space + 1)..];
        var commit = informational[(plus + 1)..].Trim();
        return (version, commit.Length == 0 ? null : commit.Length > 7 ? commit[..7] : commit);
    }
}
