using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Crews;

/// <summary>
/// Runs <c>fuseraft bot tick</c> for every shared crew with a model once a minute, in its own home and sandbox, so its
/// bots' schedules and events wake them here. The crew lease still applies: when another machine runs the project's crew,
/// the tick wakes nothing. A tick runs its wakes to the end, so one crew's long wake holds up neither the next tick nor
/// another crew.
/// </summary>
public sealed class CrewTicker(CrewHost host, IOptions<WebOptions> options, ILogger<CrewTicker> logger) : BackgroundService
{
    internal static TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, Task> _running = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.RunCrews) return;
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                _ = TickAsync();
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    internal async Task TickAsync()
    {
        var started = new List<Task>();
        foreach (var crew in host.Store.All())
        {
            if (_running.TryGetValue(crew.Id, out var previous) && !previous.IsCompleted) continue;
            if (await host.ModelAsync(crew.Id) is null) continue;
            var run = RunAsync(crew);
            _running[crew.Id] = run;
            started.Add(run);
        }
        await Task.WhenAll(started);
    }

    private async Task RunAsync(Crew crew)
    {
        try
        {
            var fuseraft = await host.CliAsync(crew);
            await fuseraft.RunInAsync(crew.Project, "bot", "tick");
            host.Ticked(crew.Id, new CrewTick(DateTimeOffset.UtcNow, null));
        }
        catch (Exception ex)
        {
            host.Ticked(crew.Id, new CrewTick(DateTimeOffset.UtcNow, ex.Message));
            logger.LogWarning(ex, "Crew {Crew}'s triggers didn't run", crew.Name);
        }
    }
}
