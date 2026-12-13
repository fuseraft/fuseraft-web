using fuseraft.Web.Models;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services;

/// <summary>Scheduled jobs, managed through <c>fuseraft schedule</c>.</summary>
public sealed class ScheduleService(FuseraftCli cli, WorkspaceAccess access, ServerAudit? audit = null)
{
    public Task<List<WireScheduledJob>> GetJobsAsync() =>
        cli.ListAsync<WireScheduledJob>("schedule", "list", "--json");

    public async Task AddJobAsync(string name, string cron, string task, AuditActor by,
        string? configPath = null, string? description = null, string? workDir = null)
    {
        List<string> args = ["schedule", "add", name, "--cron", cron, "--task", task];
        if (!string.IsNullOrWhiteSpace(configPath))  args.AddRange(["--config", access.Check(configPath, workDir)]);
        if (!string.IsNullOrWhiteSpace(description)) args.AddRange(["--description", description]);
        if (!string.IsNullOrWhiteSpace(workDir))     args.AddRange(["--work-dir", access.Check(workDir)]);
        else if (access.Roots.Count > 0)              throw new ArgumentException("Pick a working directory for the job.");
        await cli.RunAsync([.. args]);
        audit?.Record(AuditEvents.Settings, AuditEvents.ScheduledJobAdded, by, name,
            $"runs {cron}{(string.IsNullOrWhiteSpace(workDir) ? "" : $" in {workDir}")}");
    }

    public async Task RemoveJobAsync(string name, AuditActor by)
    {
        await cli.RunAsync("schedule", "remove", name);
        audit?.Record(AuditEvents.Settings, AuditEvents.ScheduledJobRemoved, by, name);
    }

    public async Task SetEnabledAsync(string name, bool enabled, AuditActor by)
    {
        await cli.RunAsync("schedule", enabled ? "enable" : "disable", name);
        audit?.Record(AuditEvents.Settings, AuditEvents.ScheduledJobChanged, by, name, enabled ? "enabled" : "disabled");
    }
}
