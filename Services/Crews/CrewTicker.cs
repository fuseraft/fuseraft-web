using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Crews;

/// <summary>
/// Runs <c>fuseraft bot tick</c> for every shared crew with a model once a minute, in its own home and sandbox, so its
/// bots' schedules and events wake them here. The crew lease still applies: when another machine runs the project's crew,
/// the tick wakes nothing. A tick runs its wakes to the end, so one crew's long wake holds up neither the next tick nor
/// another crew; one that runs past <see cref="CrewHost.TickLimit"/>, or is still running when the server stops, is killed.
/// </summary>
public sealed class CrewTicker(CrewHost host, IOptions<WebOptions> options, ILogger<CrewTicker> logger) : BackgroundService
{
    internal static TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, Task> _running = new();
    private CancellationToken _stopping;
    private bool _refusalLogged;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.RunCrews) return;
        _stopping = stoppingToken;
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                _ = TickAsync();
        }
        catch (OperationCanceledException) { /* shutting down */ }
        await Task.WhenAll(_running.Values).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    internal async Task TickAsync()
    {
        if (host.Refusal is { } refusal)
        {
            if (!_refusalLogged && host.Store.All().Count > 0)
                logger.LogWarning("Shared crews' triggers don't run: {Refusal}", refusal);
            _refusalLogged = true;
            return;
        }
        var started = new List<Task>();
        try
        {
            foreach (var crew in host.Store.All())
            {
                if (_running.TryGetValue(crew.Id, out var previous) && !previous.IsCompleted) continue;
                var run = RunAsync(crew);
                _running[crew.Id] = run;
                started.Add(run);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Couldn't read the shared crews");
        }
        await Task.WhenAll(started);
    }

    private async Task RunAsync(Crew crew)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stopping);
        limit.CancelAfter(host.TickLimit);
        try
        {
            if (await host.ModelAsync(crew.Id) is null) return;
            var fuseraft = await host.CliAsync(crew);
            await fuseraft.RunInAsync(crew.Project, limit.Token, "bot", "tick");
            host.Ticked(crew.Id, new CrewTick(DateTimeOffset.UtcNow, null));
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            host.Ticked(crew.Id, new CrewTick(DateTimeOffset.UtcNow, "Stopped when the server stopped."));
        }
        catch (OperationCanceledException)
        {
            var error = $"Stopped after {host.TickLimit.TotalMinutes:0} minutes (Fuseraft:CrewTickMinutes).";
            host.Ticked(crew.Id, new CrewTick(DateTimeOffset.UtcNow, error));
            logger.LogWarning("Crew {Crew}'s triggers ran too long: {Error}", crew.Name, error);
        }
        catch (Exception ex)
        {
            host.Ticked(crew.Id, new CrewTick(DateTimeOffset.UtcNow, ex.Message));
            logger.LogWarning(ex, "Crew {Crew}'s triggers didn't run", crew.Name);
        }
    }
}
