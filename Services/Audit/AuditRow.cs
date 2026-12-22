using fuseraft.Web.Models;

namespace fuseraft.Web.Services.Audit;

/// <summary>One line of any audit log the Audit page shows, the server's or a bot's, in the server log's terms.</summary>
public sealed record AuditRow
{
    /// <summary>The log it came from, as <see cref="IAuditSource.Id"/>.</summary>
    public required string SourceId { get; init; }
    public required string Source   { get; init; }
    public long           Seq       { get; init; }
    public DateTimeOffset At        { get; init; }
    public string         Category  { get; init; } = "";
    public string         Event     { get; init; } = "";
    public string         Outcome   { get; init; } = "ok";
    public string?        ActorId   { get; init; }
    public string?        Actor     { get; init; }
    public string?        Via       { get; init; }
    public string?        Address   { get; init; }
    public string?        Target    { get; init; }
    public string?        Detail    { get; init; }
    public string?        Scope     { get; init; }
    public string         Hash      { get; init; } = "";

    public const string ServerId    = "server";
    public const string ServerLabel = "this server";

    public static AuditRow Of(ServerAuditEntry e, string sourceId = ServerId, string source = ServerLabel) => new()
    {
        SourceId = sourceId, Source = source, Seq = e.Seq, At = e.At, Category = e.Category, Event = e.Event, Outcome = e.Outcome,
        ActorId = e.ActorId, Actor = e.Actor, Via = e.Via, Address = e.Address, Target = e.Target, Detail = e.Detail,
        Scope = e.Scope, Hash = e.Hash,
    };

    /// <summary>
    /// A bot's line: the person who answered or enabled is the actor; a call the bot's rules decided, or a wake, is the
    /// bot's own. What it was about is the detail, and the run it was in the scope.
    /// </summary>
    public static AuditRow Of(WireBotAuditEntry e, string sourceId, string source, string bot) => new()
    {
        SourceId = sourceId, Source = source, Seq = e.Seq, At = e.At, Category = AuditEvents.Bot, Event = e.Event,
        Outcome  = e.Event is "refused" or "denied" ? "denied" : "ok",
        Actor    = e.By is { Length: > 0 } by ? by : bot,
        Via      = e.By is { Length: > 0 } ? "person" : e.Rule is { Length: > 0 } ? "rules" : e.Where,
        Target   = bot,
        Detail   = BotAuditText.Describe(e, markdown: false) + (e.Rule is { Length: > 0 } rule ? $" (rule: {rule})" : ""),
        Scope    = e.RunId is { } run ? $"run:{run}" : null,
        Hash     = e.Hash,
    };
}

/// <summary>A bot's audit line in words, for the Bots page (markdown) and the Audit page (plain).</summary>
public static class BotAuditText
{
    public static string Describe(WireBotAuditEntry e, bool markdown = true)
    {
        string Code(string s) => markdown ? $"`{s}`" : s;
        var what = e.Request is { } r
            ? r.Kind switch
            {
                "shell_command" => $"run {Code(r.Subject)}",
                "file_write"    => $"{r.Action} {Code(r.Subject)}",
                _               => $"{r.Plugin} {r.Action} {r.Subject}".Trim(),
            }
            : e.Detail ?? "";
        return e.Event switch
        {
            "wake"     => $"woke: {e.Detail}",
            "wakeEnd"  => $"wake ended: {e.Detail}",
            "teamRun"    => $"ran team {e.Detail}",
            "teamRunEnd" => $"team run ended: {e.Detail}",
            "enabled"  => e.Detail ?? "enabled",
            "answered" => e.Detail ?? "",
            _          => what,
        };
    }

    public static string BadgeClass(string evt) => evt switch
    {
        "refused" or "denied"                => "badge-err",
        "asked"                              => "badge-warn",
        "allowed" or "approved" or "enabled" => "badge-ok",
        _                                    => "badge-muted",
    };
}
