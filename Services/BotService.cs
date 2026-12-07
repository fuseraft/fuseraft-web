using fuseraft.Web.Models;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services;

/// <summary>
/// The bots of a workspace, through <c>fuseraft bot</c> run in that workspace: a bot belongs to the project its file
/// is in (<c>.fuseraft/bots/&lt;name&gt;.md</c>), and its notes, inbox and runs to the user's fuseraft home.
/// </summary>
public sealed class BotService(FuseraftCli cli, WorkspaceAccess access)
{
    public Task<List<WireBot>> ListAsync(string workspace) =>
        cli.ListInAsync<WireBot>(access.Check(workspace), "bot", "list", "--json");

    public Task<WireBot> ShowAsync(string workspace, string bot) =>
        cli.ItemInAsync<WireBot>(access.Check(workspace), "bot", "show", bot, "--json");

    /// <summary>Which machine runs the project's shared bots (docs: bots.md#crews-across-machines).</summary>
    public Task<WireCrew> CrewAsync(string workspace) =>
        cli.ItemInAsync<WireCrew>(access.Check(workspace), "crew", "status", "--cached", "--json");

    public Task<WireCrew> TakeCrewAsync(string workspace) =>
        cli.ItemInAsync<WireCrew>(access.Check(workspace), "crew", "take", "--yes", "--json");

    public Task<WireCrew> ReleaseCrewAsync(string workspace) =>
        cli.ItemInAsync<WireCrew>(access.Check(workspace), "crew", "release", "--json");

    public Task<List<WireBotInboxItem>> InboxAsync(string workspace) =>
        cli.ListInAsync<WireBotInboxItem>(access.Check(workspace), "bot", "inbox", "--json");

    public Task<List<WireBotRun>> LogAsync(string workspace, string bot, int limit = 20) =>
        cli.ListInAsync<WireBotRun>(access.Check(workspace), "bot", "log", bot, "-n", limit.ToString(), "--json");

    /// <summary>Creates a bot file in the workspace.</summary>
    public Task<WireBot> CreateAsync(string workspace, NewBot bot)
    {
        List<string> args = ["bot", "new", bot.Name.Trim(), "--description", bot.Description.Trim(), "--goal", bot.Goal.Trim()];
        if (bot.FullTools) args.AddRange(["--tools", "*"]);
        if (!string.IsNullOrWhiteSpace(bot.Model)) args.AddRange(["--model", bot.Model.Trim()]);
        if (!string.IsNullOrWhiteSpace(bot.Cron)) args.AddRange(["--cron", bot.Cron.Trim()]);
        foreach (var e in bot.Events) args.AddRange(["--event", e]);
        foreach (var rule in bot.Allow.Where(r => !string.IsNullOrWhiteSpace(r))) args.AddRange(["--allow", rule.Trim()]);
        if (bot.Worktree) args.Add("--worktree");
        args.Add("--json");
        return cli.ItemInAsync<WireBot>(access.Check(workspace), [.. args]);
    }

    /// <summary>One wake now; returns when it's over, which can take as long as the bot's <c>maxMinutes</c>.</summary>
    public Task<WireBotRun> WakeAsync(string workspace, string bot, string? message)
    {
        List<string> args = ["bot", "wake", bot];
        if (!string.IsNullOrWhiteSpace(message)) args.Add(message.Trim());
        args.Add("--json");
        return cli.ItemInAsync<WireBotRun>(access.Check(workspace), [.. args]);
    }

    /// <summary>
    /// The bot's audit log, newest last, and its check. With <paramref name="expect"/>, a head seen earlier, the check also
    /// fails when that line is gone.
    /// </summary>
    public async Task<WireBotAudit> AuditAsync(string workspace, string bot, string? expect, int limit = 100)
    {
        var dir     = access.Check(workspace);
        var entries = cli.ListInAsync<WireBotAuditEntry>(dir, "bot", "audit", bot, "-n", limit.ToString(System.Globalization.CultureInfo.InvariantCulture), "--json");
        string[] verify = expect is { Length: > 0 } ? ["bot", "audit", bot, "--verify", "--expect", expect, "--json"] : ["bot", "audit", bot, "--verify", "--json"];
        var check = cli.ItemInAsync<WireBotAuditCheck>(dir, verify);
        return new WireBotAudit { Check = await check, Entries = await entries };
    }

    /// <remarks><paramref name="by"/> is recorded as who answered (the CLI's <c>--by</c>, 1.41.0+).</remarks>
    public Task<WireBotInboxItem> ApproveAsync(string workspace, string bot, string id, bool always, string by) =>
        Resolve(workspace, by, always ? ["bot", "approve", bot, id, "--always"] : ["bot", "approve", bot, id]);

    public Task DenyAsync(string workspace, string bot, string id, string? reason, string by) =>
        Resolve(workspace, by, string.IsNullOrWhiteSpace(reason)
            ? ["bot", "deny", bot, id]
            : ["bot", "deny", bot, id, reason.Trim()]);

    public Task AnswerAsync(string workspace, string bot, string id, string answer, string by) =>
        Resolve(workspace, by, ["bot", "answer", bot, id, answer.Trim()]);

    public Task SendAsync(string workspace, string bot, string message) =>
        cli.RunInAsync(access.Check(workspace), "bot", "send", bot, message.Trim());

    /// <summary>Lets the bot run here with what its file allows; the page shows the person that first.</summary>
    public Task<WireBot> EnableAsync(string workspace, string bot) =>
        cli.ItemInAsync<WireBot>(access.Check(workspace), "bot", "enable", bot, "--json");

    public Task SetPausedAsync(string workspace, string bot, bool paused) =>
        cli.ItemInAsync<WireBot>(access.Check(workspace), "bot", paused ? "pause" : "resume", bot, "--json");

    public Task RemoveAsync(string workspace, string bot) =>
        cli.RunInAsync(access.Check(workspace), "bot", "rm", bot, "--yes");

    private Task<WireBotInboxItem> Resolve(string workspace, string by, string[] args) =>
        cli.ItemInAsync<WireBotInboxItem>(access.Check(workspace), [.. args, "--by", $"{by} (fuseraft-web)", "--json"]);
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
}
