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

    public Task ApproveAsync(string workspace, string bot, string id, bool always) =>
        Resolve(workspace, always ? ["bot", "approve", bot, id, "--always", "--json"] : ["bot", "approve", bot, id, "--json"]);

    public Task DenyAsync(string workspace, string bot, string id, string? reason) =>
        Resolve(workspace, string.IsNullOrWhiteSpace(reason)
            ? ["bot", "deny", bot, id, "--json"]
            : ["bot", "deny", bot, id, reason.Trim(), "--json"]);

    public Task AnswerAsync(string workspace, string bot, string id, string answer) =>
        Resolve(workspace, ["bot", "answer", bot, id, answer.Trim(), "--json"]);

    public Task SendAsync(string workspace, string bot, string message) =>
        cli.RunInAsync(access.Check(workspace), "bot", "send", bot, message.Trim());

    /// <summary>Lets the bot run here with what its file allows; the page shows the person that first.</summary>
    public Task<WireBot> EnableAsync(string workspace, string bot) =>
        cli.ItemInAsync<WireBot>(access.Check(workspace), "bot", "enable", bot, "--json");

    public Task SetPausedAsync(string workspace, string bot, bool paused) =>
        cli.ItemInAsync<WireBot>(access.Check(workspace), "bot", paused ? "pause" : "resume", bot, "--json");

    public Task RemoveAsync(string workspace, string bot) =>
        cli.RunInAsync(access.Check(workspace), "bot", "rm", bot, "--yes");

    private Task Resolve(string workspace, string[] args) =>
        cli.ItemInAsync<WireBotInboxItem>(access.Check(workspace), args);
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
