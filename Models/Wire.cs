namespace fuseraft.Web.Models;

// The server's side of fuseraft's wire protocol (docs/protocol.md in fuseraft-cli). These mirror the
// JSON, not fuseraft's internal types, so a fuseraft refactor can't break the server's build.

public sealed record WireSession
{
    public string    SessionId        { get; init; } = "";
    public string    Task             { get; init; } = "";
    public string?   WorkingDirectory { get; init; }
    public string?   ConfigPath       { get; init; }
    public DateTime  StartedAt        { get; init; }
    public DateTime  LastUpdatedAt    { get; init; }
    public bool      IsComplete       { get; init; }
    public int       TurnCount        { get; init; }
}

public sealed record WireSessionDetail
{
    public string                 SessionId        { get; init; } = "";
    public string                 Task             { get; init; } = "";
    public string?                WorkingDirectory { get; init; }
    public string                 ConfigPath       { get; init; } = "";
    public DateTime               StartedAt        { get; init; }
    public DateTime               LastUpdatedAt    { get; init; }
    public bool                   IsComplete       { get; init; }
    public List<WireAgentMessage> Messages         { get; init; } = [];
}

public sealed record WireAgentMessage
{
    public string             AgentName           { get; init; } = "";
    public string             Role                { get; init; } = "assistant";
    public string             Content             { get; init; } = "";
    public int                TurnIndex           { get; init; }
    public DateTime           Timestamp           { get; init; }
    public int?               InputTokens         { get; init; }
    public int?               OutputTokens        { get; init; }
    public bool               IsCompactionSummary { get; init; }
    public List<WireToolCall> ToolCalls           { get; init; } = [];
    /// <summary>The whole prompt, cached part included; null when the provider didn't say how much was cached (CLI v1.56.0+).</summary>
    public long?              PromptTokens        { get; init; }
    public long?              CacheReadTokens     { get; init; }
    public long?              CacheWriteTokens    { get; init; }
    /// <summary>What the turn cost in dollars: list prices, or the agent's own figure when <see cref="CostReported"/>.</summary>
    public decimal?           CostUsd             { get; init; }
    public bool               CostReported        { get; init; }

    /// <summary>A routing correction the orchestrator injected, not something an agent or human said.</summary>
    public bool IsOrchestratorCorrection => AgentName == "Orchestrator";
}

public sealed record WireToolCall
{
    public string  Name        { get; init; } = "";
    public string? ArgsSummary { get; init; }
    public bool    Succeeded   { get; init; }
}

public sealed record WireReplSession
{
    public string   SessionId        { get; init; } = "";
    public string   ModelId          { get; init; } = "";
    public string   Cwd              { get; init; } = "";
    public string?  Title            { get; init; }
    public string?  AutoTitle        { get; init; }
    public DateTime StartedAt        { get; init; }
    public DateTime LastUpdatedAt    { get; init; }
    public int      TurnIndex        { get; init; }
    public string   FirstUserMessage { get; init; } = "";
    /// <summary>The bot whose conversation this is: opened from the Bots page, never as a plain chat.</summary>
    public string?  Bot              { get; init; }

    public string DisplayName => Title ?? AutoTitle ?? FirstUserMessage;
}

public sealed record WireContextItem
{
    public string                Name        { get; init; } = "";
    public string?               Description { get; init; }
    public string                SourcePath  { get; init; } = "";
    public DateTime              ImportedAt  { get; init; }
    public long                  SizeBytes   { get; init; }
    public List<WireContextFile> Files       { get; init; } = [];
}

public sealed record WireContextFile
{
    public string RelativePath { get; init; } = "";
    public long   SizeBytes    { get; init; }
}

public sealed record WireScheduledJob
{
    public string          Name        { get; init; } = "";
    public string?         Description { get; init; }
    public string          Cron        { get; init; } = "";
    public string          Task        { get; init; } = "";
    public string?         Config      { get; init; }
    public string?         WorkDir     { get; init; }
    public bool            Enabled     { get; init; }
    public bool            Due         { get; init; }
    public DateTimeOffset  CreatedAt   { get; init; }
    public DateTimeOffset? LastRun     { get; init; }
    public DateTimeOffset? NextRun     { get; init; }
    /// <summary>0 when the last run succeeded; null if it hasn't run, or ran under fuseraft before 1.21.</summary>
    public int?            LastExitCode { get; init; }
}

public sealed record WireMemory
{
    public string Guid        { get; init; } = "";
    public string Name        { get; init; } = "";
    public string Type        { get; init; } = "";
    public string Description { get; init; } = "";
    public string Body        { get; init; } = "";
}

public sealed record WireMemoryAgent
{
    public string Agent { get; init; } = "";
    public int    Count { get; init; }
}

public sealed record WireConfigSummary
{
    public string       Path          { get; init; } = "";
    public string?      Name          { get; init; }
    public string?      Description   { get; init; }
    public List<string> Agents        { get; init; } = [];
    public string?      SelectionType { get; init; }
    public string?      Error         { get; init; }

    /// <summary>The markdown agent files the team names, as full paths; empty before CLI 1.35.0.</summary>
    public List<string> AgentFiles    { get; init; } = [];

    /// <summary>How the flow runs, in team-file words: <c>steps</c>; older CLIs could report a pattern's name.</summary>
    public string? Flow => SelectionType == "statemachine" ? "steps" : SelectionType;
}

public sealed record WireValidation
{
    public string             Path   { get; init; } = "";
    public bool               Valid  { get; init; }
    public List<WireIssue>    Issues { get; init; } = [];
    public WireConfigSummary? Config { get; init; }

    /// <summary>The team's markdown agent files, even when it doesn't load; empty before CLI 1.35.0.</summary>
    public List<string>       AgentFiles { get; init; } = [];
}

public sealed record WireIssue
{
    public string Level   { get; init; } = "";
    public string Message { get; init; } = "";
}

public sealed record WireTemplate
{
    public string Key         { get; init; } = "";
    public string Label       { get; init; } = "";
    public string Description { get; init; } = "";
}

public sealed record WireInitResult
{
    public string       Template   { get; init; } = "";
    public string       Model      { get; init; } = "";
    public string?      Endpoint   { get; init; }
    public string       ConfigPath { get; init; } = "";
    public List<string> AgentFiles { get; init; } = [];
}

public sealed record WirePlugin
{
    public string             Name      { get; init; } = "";
    public string             Source    { get; init; } = "";
    public List<WireFunction> Functions { get; init; } = [];
}

public sealed record WireFunction
{
    public string Name        { get; init; } = "";
    public string Description { get; init; } = "";
}

/// <summary>A model from <c>fuseraft models --json</c>.</summary>
public sealed record WireModel
{
    public string Id      { get; init; } = "";
    public bool   Current { get; init; }
}

/// <summary>A global setting from <c>fuseraft settings show --json</c>; <c>Value</c> is null when unset, which takes <c>Default</c>.</summary>
public sealed record WireSetting
{
    public string        Key         { get; init; } = "";
    /// <summary><c>text</c>, <c>bool</c>, <c>integer</c>, <c>number</c>, <c>choice</c> or <c>list</c>.</summary>
    public string        Kind        { get; init; } = "";
    public string        Description { get; init; } = "";
    public string?       Value       { get; init; }
    public string?       Default     { get; init; }
    public double?       Min         { get; init; }
    public double?       Max         { get; init; }
    public List<string>? Choices     { get; init; }
    public bool          Clearable   { get; init; }
}

/// <summary>
/// A tool category: from <c>fuseraft settings tools --json</c> (what new chats start with) or a chat's <c>tools</c> event
/// (what that chat has). <c>Tools</c> is null for skills and MCP servers until a chat loads them.
/// </summary>
public sealed record WireToolCategory
{
    public string          Name        { get; init; } = "";
    public string          Description { get; init; } = "";
    /// <summary>Off unless <c>repl.plugins</c> names it.</summary>
    public bool            Optional    { get; init; }
    public bool            Enabled     { get; init; }
    /// <summary>Chat only: <c>"safe mode"</c> when safe mode is keeping it off.</summary>
    public string?         Blocked     { get; init; }
    public List<WireTool>? Tools       { get; init; }

    public bool IsMcp => Name.StartsWith("mcp:", StringComparison.OrdinalIgnoreCase);
    public string Label => IsMcp ? Name[4..] : Name;
}

public sealed record WireTool
{
    public string  Name        { get; init; } = "";
    public string  Description { get; init; } = "";
    public bool    Enabled     { get; init; }
    /// <summary>Chat only: <c>"safe mode"</c> or <c>"restricted"</c> when something else is keeping it off.</summary>
    public string? Blocked     { get; init; }
}

/// <summary>A chat's <c>tools</c> event: its tools, sent after <c>ready</c> and after anything changes them.</summary>
public sealed record WireChatTools
{
    public bool                   SafeMode        { get; init; }
    /// <summary>How many tools the model is offered.</summary>
    public int                    Active          { get; init; }
    /// <summary>False when the chat's switches differ from what new chats start with.</summary>
    public bool                   MatchesDefaults { get; init; }
    public List<WireToolCategory> Categories      { get; init; } = [];
}

/// <summary>A bot as <c>fuseraft bot list --json</c> describes it (fuseraft-cli docs/protocol.md#bot).</summary>
public sealed record WireBot
{
    public string               Name         { get; init; } = "";
    public string               Description  { get; init; } = "";
    public string               Goal         { get; init; } = "";
    public string?              Model        { get; init; }
    public List<string>?        Tools        { get; init; }
    public List<WireBotTrigger> Triggers     { get; init; } = [];
    public List<string>         Allow        { get; init; } = [];
    public string               Workspace    { get; init; } = "shared";
    public string               TimeZone     { get; init; } = "";
    public WireBotBudget        Budget       { get; init; } = new();
    public bool                 Paused       { get; init; }
    /// <summary>Who holds the bot's lock: a wake or a chat. Null when it's free.</summary>
    public string?              Busy         { get; init; }
    public int                  WakesToday   { get; init; }
    public WireBotRun?          LastRun      { get; init; }
    public int                  PendingInbox { get; init; }
    public int                  UnreadMail   { get; init; }
    public string?              SessionId    { get; init; }
    public string               SourcePath   { get; init; } = "";
    public string?              Notes        { get; init; }
    /// <summary><c>enabled</c>, <c>notEnabled</c> or <c>changed</c> (its file changed since). Missing from an older CLI: enabled.</summary>
    public string               Enablement   { get; init; } = "enabled";
    public long                 TokensToday  { get; init; }
    /// <summary>A personal bot: it runs on the machine it's defined on, outside the project's crew.</summary>
    public bool                 Personal     { get; init; }
    /// <summary><c>approvals.ask</c>: calls a person approves every time (CLI 1.41.0+).</summary>
    public List<string>         Ask          { get; init; } = [];
    /// <summary><c>approvals.deny</c>: calls refused outright (CLI 1.41.0+).</summary>
    public List<string>         Deny         { get; init; } = [];
    /// <summary><c>approvals.approvers</c>: who may approve each ask rule that names anyone (CLI 1.41.0+).</summary>
    public Dictionary<string, List<string>> Approvers { get; init; } = [];
    /// <summary><c>teams</c>: the team files it may run with <c>bot_run_team</c> (CLI 1.53.0+).</summary>
    public List<WireBotTeam>    Teams        { get; init; } = [];
    /// <summary><c>escalate</c>: who its stuck work items go to (CLI 1.55.0+).</summary>
    public string?              Escalate     { get; init; }
    /// <summary>Work items a parallel wake of it is working on now (CLI 1.55.0+).</summary>
    public List<string>         Lanes        { get; init; } = [];

    /// <summary>Nothing wakes the bot until a person enables it (again).</summary>
    public bool NeedsEnabling => Enablement is "notEnabled" or "changed";

    /// <summary>An <c>approvals.allow</c> entry lets it run any shell command unasked.</summary>
    public bool AnyShell => Allow.Any(a => a.Trim().Equals("shell", StringComparison.OrdinalIgnoreCase) || a.Trim().Equals("shell_run", StringComparison.OrdinalIgnoreCase));
}

/// <summary>One step of a work item's history (CLI 1.55.0+).</summary>
public sealed record WireWorkEvent
{
    public DateTimeOffset At      { get; init; }
    public string         By      { get; init; } = "";
    public string         State   { get; init; } = "";
    public string         Station { get; init; } = "";
    public string?        Note    { get; init; }
    public string?        Run     { get; init; }
}

public sealed record WireWorkWait
{
    public string         Reason { get; init; } = "";
    public string?        Person { get; init; }
    public DateTimeOffset Since  { get; init; }
}

/// <summary>A crew's work item, as <c>work list --json</c> gives it (CLI 1.55.0+).</summary>
public sealed record WireWorkItem
{
    public string              Id        { get; init; } = "";
    public string              Title     { get; init; } = "";
    public string?             Detail    { get; init; }
    public string?             Source    { get; init; }
    public string              Station   { get; init; } = "";
    public string              State     { get; init; } = "queued";
    public string?             Owner     { get; init; }
    public List<string>        DependsOn { get; init; } = [];
    public DateTimeOffset      CreatedAt { get; init; }
    public DateTimeOffset      UpdatedAt { get; init; }
    public WireWorkWait?       WaitingOn { get; init; }
    public long                Tokens    { get; init; }
    public int                 Wakes     { get; init; }
    public int                 Returns   { get; init; }
    public string?             Branch    { get; init; }
    public List<string>        Reports   { get; init; } = [];
    public List<WireWorkEvent> History   { get; init; } = [];

    public bool IsOpen   => State is not ("done" or "failed" or "cancelled");
    public bool IsActive => State is "claimed" or "building" or "inReview";
    public bool Waiting  => State == "waitingOnPerson";

    /// <summary>From being added to being done, or to now while it's open.</summary>
    public TimeSpan Age(DateTimeOffset now) => (IsOpen ? now : UpdatedAt) - CreatedAt;
}

/// <summary>The organization policy, as <c>policy --json</c> gives it (CLI 1.55.0+).</summary>
public sealed record WirePolicy
{
    public string                           Path          { get; init; } = "";
    public bool                             Present       { get; init; }
    public List<string>                     Deny          { get; init; } = [];
    public List<string>                     Ask           { get; init; } = [];
    public Dictionary<string, List<string>> Approvers     { get; init; } = [];
    public bool                             AllowAnyShell { get; init; } = true;
    public WirePolicyBudget?                Budget        { get; init; }
    public List<string>                     EndRequires   { get; init; } = [];
    public List<string>                     Broken        { get; init; } = [];
}

public sealed record WirePolicyBudget
{
    public int?  MaxWakesPerDay  { get; init; }
    public int?  MaxMinutes      { get; init; }
    public long? MaxTokens       { get; init; }
    public long? MaxTokensPerDay { get; init; }
    public int?  MaxTeamMinutes  { get; init; }
    public int?  MaxParallel     { get; init; }
}

/// <summary>Where a project's crew runs, as <c>crew --json</c> says it.</summary>
public sealed record WireCrew
{
    /// <summary><c>local</c> (no shared crew), <c>here</c>, <c>elsewhere</c> or <c>unavailable</c>.</summary>
    public string          Mode         { get; init; } = "local";
    public string?         Holder       { get; init; }
    public DateTimeOffset? RenewedAt    { get; init; }
    public DateTimeOffset? ExpiresAt    { get; init; }
    public string?         Problem      { get; init; }
    public bool            LeaseOff     { get; init; }
    public string?         TookOverFrom { get; init; }
}

/// <summary>A machine's bots, as <c>fuseraft bot serve</c>'s <c>GET /bots</c> returns them.</summary>
public sealed record WireMachineBots
{
    public string                 Machine  { get; init; } = "";
    public string                 Project  { get; init; } = "";
    public WireCrew?              Crew     { get; init; }
    public List<WireBot>          Bots     { get; init; } = [];
    public List<WireBotInboxItem> Inbox    { get; init; } = [];
    public List<string>           Problems { get; init; } = [];
}

public sealed record WireBotTrigger
{
    public string          Kind        { get; init; } = "";
    public string?         Cron        { get; init; }
    public string?         Event       { get; init; }
    public string          Description { get; init; } = "";
    public DateTimeOffset? Next        { get; init; }
    /// <summary>For a poll trigger: the command it runs (CLI 1.55.0+).</summary>
    public string?         Command     { get; init; }
    public string?         Forge       { get; init; }
    /// <summary>The station its items are queued at instead of waking the bot (CLI 1.55.0+).</summary>
    public string?         Queue       { get; init; }
}

public sealed record WireBotBudget
{
    public int MaxWakesPerDay { get; init; }
    public int MaxAudits      { get; init; }
    public int MaxMinutes     { get; init; }
    public long MaxTokens       { get; init; }
    public long MaxTokensPerDay { get; init; }
    /// <summary>Minutes one team run may take (CLI 1.53.0+); 0 from an older CLI.</summary>
    public int MaxTeamMinutes   { get; init; }
    /// <summary>Minutes an item may sit unchanged before it's nudged (CLI 1.55.0+).</summary>
    public int MaxItemMinutes   { get; init; }
    /// <summary>Wakes side by side, one per work item (CLI 1.55.0+); 1 from an older CLI.</summary>
    public int MaxParallel      { get; init; } = 1;
}

/// <summary>A team file a bot may run.</summary>
public sealed record WireBotTeam
{
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
}

/// <summary>A team run a wake started with <c>bot_run_team</c> (CLI 1.53.0+).</summary>
public sealed record WireBotTeamRun
{
    public string          Team         { get; init; } = "";
    public string          Task         { get; init; } = "";
    public DateTimeOffset  StartedAt    { get; init; }
    public DateTimeOffset? EndedAt      { get; init; }
    public string?         SessionId    { get; init; }
    /// <summary>The session this run continued; null for a fresh run (CLI 1.55.0+).</summary>
    public string?         ResumedFrom  { get; init; }
    /// <summary>The agent whose turn ended last, updated while the run goes (CLI 1.55.0+).</summary>
    public string?         Agent        { get; init; }
    /// <summary><c>running</c>, <c>complete</c>, <c>failed</c>, <c>timedOut</c>, <c>overBudget</c> or <c>interrupted</c>.</summary>
    public string          Outcome      { get; init; } = "";
    public int             Turns        { get; init; }
    public long            InputTokens  { get; init; }
    public long            OutputTokens { get; init; }
    public string?         Report       { get; init; }
    public List<string>    Denied       { get; init; } = [];
    public string?         EventsPath   { get; init; }
    public string?         Error        { get; init; }

    /// <summary>Stopped before it completed, with a checkpoint its bot can continue from.</summary>
    public bool Resumable => SessionId is { Length: > 0 } && Outcome is "failed" or "timedOut" or "overBudget" or "interrupted";
}

/// <summary>One wake of a bot, as <c>bot log --json</c> and <c>bot wake --json</c> describe it.</summary>
public sealed record WireBotRun
{
    public string          Id           { get; init; } = "";
    public string          Trigger      { get; init; } = "";
    public DateTimeOffset  StartedAt    { get; init; }
    public DateTimeOffset? EndedAt      { get; init; }
    public string          Outcome      { get; init; } = "";
    public double?         Score        { get; init; }
    public string?         Missing      { get; init; }
    public string?         Report       { get; init; }
    public int             ToolCalls    { get; init; }
    public long            InputTokens  { get; init; }
    public long            OutputTokens { get; init; }
    public List<string>    Denied       { get; init; } = [];
    public List<string>    FilesChanged { get; init; } = [];
    public string?         Error        { get; init; }
    /// <summary>The team runs it started; their tokens are in the run's own (CLI 1.53.0+).</summary>
    public List<WireBotTeamRun> TeamRuns { get; init; } = [];

    public bool Failed => Outcome is "failed" or "timedOut" or "judgeFailed";
}

/// <summary>Something a bot is waiting on a person for, as <c>bot inbox --json</c> lists it.</summary>
public sealed record WireBotInboxItem
{
    public string         Bot           { get; init; } = "";
    public string         Id            { get; init; } = "";
    /// <summary><c>approval</c> or <c>question</c>.</summary>
    public string         Kind          { get; init; } = "";
    public string         Status        { get; init; } = "";
    public string         Description   { get; init; } = "";
    /// <summary>The rule "approve always" adds; null when the call can only be approved once.</summary>
    public string?        SuggestedRule { get; init; }
    public DateTimeOffset CreatedAt     { get; init; }
    /// <summary>Who resolved it, for the record (CLI 1.41.0+).</summary>
    public string?        ResolvedBy    { get; init; }
    /// <summary>For an "always" approval, the bot file its rule was written into; null when it was kept as a grant (CLI 1.41.0+).</summary>
    public string?        RuleAddedTo   { get; init; }
    /// <summary>Who may approve it, by user name or crew role; empty means anyone who may answer (CLI 1.41.0+).</summary>
    public List<string>   Approvers     { get; init; } = [];
}

/// <summary>A call a bot asked to make, as its audit log records it.</summary>
public sealed record WireBotApprovalRequest
{
    public string  Kind    { get; init; } = "";
    public string? Plugin  { get; init; }
    public string? Action  { get; init; }
    public string  Subject { get; init; } = "";
}

/// <summary>One line of a bot's audit log (<c>bot audit --json</c>, <c>GET /bots/{name}/audit</c>; CLI 1.41.0+).</summary>
public sealed record WireBotAuditEntry
{
    public long                    Seq     { get; init; }
    public DateTimeOffset          At      { get; init; }
    /// <summary>wake, wakeEnd, allowed, asked, refused, approved, denied, answered or enabled.</summary>
    public string                  Event   { get; init; } = "";
    public string?                 RunId   { get; init; }
    public string?                 Where   { get; init; }
    public WireBotApprovalRequest? Request { get; init; }
    public string?                 Rule    { get; init; }
    public string?                 By      { get; init; }
    public string?                 Detail  { get; init; }
    public string                  Hash    { get; init; } = "";
}

/// <summary>Whether a bot's audit log's hash chain is intact, and its last line's hash.</summary>
public sealed record WireBotAuditCheck
{
    public string  Bot     { get; init; } = "";
    public bool    Intact  { get; init; }
    public int     Lines   { get; init; }
    public string? Head    { get; init; }
    public string? Problem { get; init; }
    /// <summary>The last good line's number, which is more than <see cref="Lines"/> once early lines were deleted. Set by this server's check only.</summary>
    public long?   Seq     { get; init; }
}

/// <summary>A bot's audit log and its check.</summary>
public sealed record WireBotAudit
{
    public WireBotAuditCheck       Check   { get; init; } = new();
    public List<WireBotAuditEntry> Entries { get; init; } = [];
}
