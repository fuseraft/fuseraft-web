using fuseraft.Web.Services.Audit;
using fuseraft.Web.Models;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Crews;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services;

/// <summary>
/// The bots of a workspace, through <c>fuseraft bot</c> run in that workspace: a bot belongs to the project its file
/// is in (<c>.fuseraft/bots/&lt;name&gt;.md</c>), and its notes, inbox and runs to the fuseraft home the CLI runs against.
/// For a shared crew, <paramref name="gate"/> checks the person's role, and the approvers of what they answer, before
/// every command; without one the project is the person's own, and they may do anything in it.
/// </summary>
public sealed class BotService(FuseraftCli cli, WorkspaceAccess access, CrewGate? gate = null)
{
    /// <summary>The shared crew these bots are, or null for the person's own project.</summary>
    public CrewGate? Gate => gate;

    /// <summary>Whether the person may do <paramref name="permission"/>; always, in their own project.</summary>
    public bool Can(CrewPermission permission) => gate?.Can(permission) ?? true;

    /// <summary>Whether the person may answer <paramref name="item"/>; always, in their own project.</summary>
    public bool MayAnswer(WireBotInboxItem item) => gate?.MayAnswer(item) ?? true;

    private string Dir(string workspace, CrewPermission permission)
    {
        gate?.Require(permission);
        return access.Check(workspace);
    }

    /// <summary>For a crew, <c>--by</c> so the audit log names the person; left out otherwise, for a CLI before 1.41.0.</summary>
    private string[] By => gate is null ? [] : ["--by", gate.By];

    public Task<List<WireBot>> ListAsync(string workspace) =>
        cli.ListInAsync<WireBot>(Dir(workspace, CrewPermission.View), "bot", "list", "--json");

    public Task<WireBot> ShowAsync(string workspace, string bot) =>
        cli.ItemInAsync<WireBot>(Dir(workspace, CrewPermission.View), "bot", "show", bot, "--json");

    /// <summary>Which machine runs the project's shared bots (docs: bots.md#crews-across-machines).</summary>
    public Task<WireCrew> CrewAsync(string workspace) =>
        cli.ItemInAsync<WireCrew>(Dir(workspace, CrewPermission.View), "crew", "status", "--cached", "--json");

    public Task<WireCrew> TakeCrewAsync(string workspace) =>
        cli.ItemInAsync<WireCrew>(Dir(workspace, CrewPermission.Manage), "crew", "take", "--yes", "--json");

    public Task<WireCrew> ReleaseCrewAsync(string workspace) =>
        cli.ItemInAsync<WireCrew>(Dir(workspace, CrewPermission.Manage), "crew", "release", "--json");

    public Task<List<WireBotInboxItem>> InboxAsync(string workspace) =>
        cli.ListInAsync<WireBotInboxItem>(Dir(workspace, CrewPermission.View), "bot", "inbox", "--json");

    public Task<List<WireBotRun>> LogAsync(string workspace, string bot, int limit = 20) =>
        cli.ListInAsync<WireBotRun>(Dir(workspace, CrewPermission.View), "bot", "log", bot, "-n", limit.ToString(), "--json");

    /// <summary>Creates a bot file in the workspace.</summary>
    public Task<WireBot> CreateAsync(string workspace, NewBot bot)
    {
        var dir = Dir(workspace, CrewPermission.Manage);
        List<string> args = ["bot", "new", bot.Name.Trim(), "--description", bot.Description.Trim(), "--goal", bot.Goal.Trim()];
        if (bot.FullTools) args.AddRange(["--tools", "*"]);
        if (!string.IsNullOrWhiteSpace(bot.Model)) args.AddRange(["--model", bot.Model.Trim()]);
        if (!string.IsNullOrWhiteSpace(bot.Cron)) args.AddRange(["--cron", bot.Cron.Trim()]);
        foreach (var e in bot.Events) args.AddRange(["--event", e]);
        foreach (var rule in bot.Allow.Where(r => !string.IsNullOrWhiteSpace(r))) args.AddRange(["--allow", rule.Trim()]);
        foreach (var team in bot.Teams.Where(t => !string.IsNullOrWhiteSpace(t))) args.AddRange(["--team", team.Trim()]);
        if (bot.Teams.Count > 0 && bot.TeamMinutes is { } minutes) args.AddRange(["--team-minutes", minutes.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (bot.Worktree) args.Add("--worktree");
        args.AddRange(By);
        args.Add("--json");
        return cli.ItemInAsync<WireBot>(dir, [.. args]);
    }

    /// <summary>
    /// The team files a new bot may be given (<c>.fuseraft/config/*.yaml</c>, <c>.yml</c>, <c>.json</c>), as paths from
    /// the project root, the form <c>bot new --team</c> takes.
    /// </summary>
    public IReadOnlyList<string> TeamFiles(string workspace)
    {
        var root = Dir(workspace, CrewPermission.Manage);
        var dir  = Path.Combine(root, ".fuseraft", "config");
        if (!Directory.Exists(dir)) return [];
        return [.. Directory.EnumerateFiles(dir)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".yaml" or ".yml" or ".json")
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>The wake message that has a bot continue an unfinished team run from its checkpoint (CLI 1.55.0+).</summary>
    public static string ResumeMessage(WireBotTeamRun run) =>
        $"Resume the {run.Team} team run {run.SessionId} from its checkpoint: call bot_run_team with team \"{run.Team}\" and resume \"{run.SessionId}\". " +
        $"It stopped as {run.Outcome}{(run.Error is { Length: > 0 } e ? $" ({e})" : "")}. Its task was: {run.Task}";

    /// <summary>One wake now; returns when it's over, which can take as long as the bot's <c>maxMinutes</c>.</summary>
    public Task<WireBotRun> WakeAsync(string workspace, string bot, string? message)
    {
        var dir = Dir(workspace, CrewPermission.Wake);
        List<string> args = ["bot", "wake", bot];
        if (!string.IsNullOrWhiteSpace(message)) args.Add(message.Trim());
        args.AddRange(By);
        args.Add("--json");
        return cli.ItemInAsync<WireBotRun>(dir, [.. args]);
    }

    /// <summary>
    /// The bot's audit log, newest last, and its check. With <paramref name="expect"/>, a head seen earlier, the check also
    /// fails when that line is gone.
    /// </summary>
    public async Task<WireBotAudit> AuditAsync(string workspace, string bot, string? expect, int limit = 100)
    {
        var dir     = Dir(workspace, CrewPermission.View);
        var entries = cli.ListInAsync<WireBotAuditEntry>(dir, "bot", "audit", bot, "-n", limit.ToString(System.Globalization.CultureInfo.InvariantCulture), "--json");
        string[] verify = expect is { Length: > 0 } ? ["bot", "audit", bot, "--verify", "--expect", expect, "--json"] : ["bot", "audit", bot, "--verify", "--json"];
        var check = cli.ItemInAsync<WireBotAuditCheck>(dir, verify);
        return new WireBotAudit { Check = await check, Entries = await entries };
    }

    /// <remarks>
    /// <paramref name="by"/> is recorded as who answered (the CLI's <c>--by</c>, 1.41.0+); in a crew, the signed-in person is,
    /// whatever is passed. "Always" widens the bot file, so in a crew only an owner may.
    /// </remarks>
    public Task<WireBotInboxItem> ApproveAsync(string workspace, string bot, string id, bool always, string by) =>
        Resolve(workspace, bot, id, by, always ? ["bot", "approve", bot, id, "--always"] : ["bot", "approve", bot, id], always);

    public Task DenyAsync(string workspace, string bot, string id, string? reason, string by) =>
        Resolve(workspace, bot, id, by, string.IsNullOrWhiteSpace(reason)
            ? ["bot", "deny", bot, id]
            : ["bot", "deny", bot, id, reason.Trim()]);

    public Task AnswerAsync(string workspace, string bot, string id, string answer, string by) =>
        Resolve(workspace, bot, id, by, ["bot", "answer", bot, id, answer.Trim()]);

    public Task SendAsync(string workspace, string bot, string message) =>
        cli.RunInAsync(Dir(workspace, CrewPermission.Wake), ["bot", "send", bot, message.Trim(), .. By]);

    /// <summary>Lets the bot run here with what its file allows; the page shows the person that first.</summary>
    public Task<WireBot> EnableAsync(string workspace, string bot) =>
        cli.ItemInAsync<WireBot>(Dir(workspace, CrewPermission.Manage), ["bot", "enable", bot, .. By, "--json"]);

    public Task SetPausedAsync(string workspace, string bot, bool paused) =>
        cli.ItemInAsync<WireBot>(Dir(workspace, CrewPermission.Manage), ["bot", paused ? "pause" : "resume", bot, .. By, "--json"]);

    public async Task RemoveAsync(string workspace, string bot)
    {
        await cli.RunInAsync(Dir(workspace, CrewPermission.Manage), "bot", "rm", bot, "--yes");
        gate?.Record(AuditEvents.BotRemoved, $"removed bot {bot}");
    }

    /// <summary>The crew's work items, finished ones (kept 30 days) too (CLI 1.55.0+).</summary>
    public Task<List<WireWorkItem>> WorkAsync(string workspace) =>
        cli.ListInAsync<WireWorkItem>(Dir(workspace, CrewPermission.View), "work", "list", "--all", "--json");

    /// <summary>Queues work at a station; it wakes that bot if it has a work trigger.</summary>
    public async Task<WireWorkItem> AddWorkAsync(string workspace, string title, string station, string? detail, string by)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new InvalidOperationException("Give the work a title.");
        string[] args = ["work", "add", title.Trim(), "--station", station, .. string.IsNullOrWhiteSpace(detail) ? [] : new[] { "--detail", detail.Trim() }];
        var item = await cli.ItemInAsync<WireWorkItem>(Dir(workspace, CrewPermission.Wake), [.. args, .. Who(by), "--json"]);
        gate?.Record(AuditEvents.WorkQueued, $"queued work {item.Id} at {station}: {item.Title}");
        return item;
    }

    /// <summary>Answers an item in the exception queue, and queues it again, at <paramref name="station"/> or where it was.</summary>
    public async Task<WireWorkItem> ResolveWorkAsync(string workspace, string id, string answer, string? station, string by)
    {
        if (string.IsNullOrWhiteSpace(answer)) throw new InvalidOperationException("Write the answer.");
        string[] args = ["work", "resolve", id, answer.Trim(), .. string.IsNullOrWhiteSpace(station) ? [] : new[] { "--to", station }];
        var item = await cli.ItemInAsync<WireWorkItem>(Dir(workspace, CrewPermission.Answer), [.. args, .. Who(by), "--json"]);
        gate?.Record(AuditEvents.WorkAnswered, $"answered work {id}: {answer.Trim()}");
        return item;
    }

    public async Task<WireWorkItem> CancelWorkAsync(string workspace, string id, string by)
    {
        var item = await cli.ItemInAsync<WireWorkItem>(Dir(workspace, CrewPermission.Manage), ["work", "cancel", id, .. Who(by), "--json"]);
        gate?.Record(AuditEvents.WorkCancelled, $"cancelled work {id}");
        return item;
    }

    public async Task<WireWorkItem> RetryWorkAsync(string workspace, string id, string by)
    {
        var item = await cli.ItemInAsync<WireWorkItem>(Dir(workspace, CrewPermission.Manage), ["work", "retry", id, .. Who(by), "--json"]);
        gate?.Record(AuditEvents.WorkRetried, $"retried work {id}");
        return item;
    }

    /// <summary>The organization policy the CLI enforces on this server (CLI 1.55.0+).</summary>
    public Task<WirePolicy> PolicyAsync(string workspace) =>
        cli.ItemInAsync<WirePolicy>(Dir(workspace, CrewPermission.View), "policy", "--json");

    // In a crew the gate names the member; in a person's own project, the person and where it came from.
    private string[] Who(string by) => gate is null ? ["--by", $"{by} (fuseraft-web)"] : By;

    private async Task<WireBotInboxItem> Resolve(string workspace, string bot, string id, string by, string[] args, bool always = false)
    {
        var dir = Dir(workspace, always ? CrewPermission.Manage : CrewPermission.Answer);
        if (gate is not null)
        {
            // The approvers come from the bot file as it is now, read here rather than taken from the page.
            var item = (await cli.ListInAsync<WireBotInboxItem>(dir, "bot", "inbox", "--json")).FirstOrDefault(i => i.Bot == bot && i.Id == id)
                ?? throw new InvalidOperationException($"{bot} has no item {id} waiting.");
            gate.RequireAnswer(item);
            return await cli.ItemInAsync<WireBotInboxItem>(dir, [.. args, .. By, "--json"]);
        }
        return await cli.ItemInAsync<WireBotInboxItem>(dir, [.. args, "--by", $"{by} (fuseraft-web)", "--json"]);
    }
}

/// <summary>What the New bot form asks for.</summary>
public sealed class NewBot
{
    public string       Name        { get; set; } = "";
    public string       Description { get; set; } = "";
    public string       Goal        { get; set; } = "";
    public string?      Model       { get; set; }
    public bool         FullTools   { get; set; }
    public string?      Cron        { get; set; }
    public List<string> Events      { get; set; } = [];
    public List<string> Allow       { get; set; } = [];
    public bool         Worktree    { get; set; }
    /// <summary>Team files it may run with <c>bot_run_team</c>, as paths from the project root (CLI 1.55.0+).</summary>
    public List<string> Teams       { get; set; } = [];
    /// <summary><c>budget.maxTeamMinutes</c>; null keeps the CLI's default.</summary>
    public int?         TeamMinutes { get; set; }
}
