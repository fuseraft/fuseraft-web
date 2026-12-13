using System.Text.Json.Serialization;

namespace fuseraft.Web.Services.Webhooks;

[JsonConverter(typeof(JsonStringEnumConverter<WebhookFormat>))]
public enum WebhookFormat { Json, Slack, JsonLines }

/// <summary>A URL that's sent its owner's notifications. The signing secret lives in <see cref="WebhookStore"/>.</summary>
public sealed class Webhook
{
    public string Id      { get; init; } = Guid.NewGuid().ToString("N");
    public required string OwnerId { get; init; }
    public string Name    { get; set; } = "";
    /// <summary>Saved encrypted, since some (Slack's, Discord's) are themselves the credential.</summary>
    [JsonIgnore] public string Url { get; set; } = "";
    public WebhookFormat Format { get; set; }
    public bool Enabled   { get; set; } = true;
    /// <summary>Approvals and questions, sent the moment they're asked.</summary>
    public bool Attention { get; set; } = true;
    /// <summary>Sessions, daemon tasks and scheduled jobs that finish or fail.</summary>
    public bool Results   { get; set; } = true;
    public bool Replies   { get; set; }
    /// <summary>The audit logs' heads (<c>audit.head</c>), so a copy is kept off this server. Admins only.</summary>
    public bool Audit     { get; set; }
    /// <summary>Every line of the server's audit log as written, in order, catching up after an outage. Admins only, not Slack.</summary>
    public bool AuditLines { get; set; }
    /// <summary>The names of the headers sent with each request; their values are in <see cref="WebhookStore"/>, encrypted.</summary>
    [JsonIgnore] public IReadOnlyList<string> HeaderNames { get; internal set; } = [];
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;

    public bool Wants(string category) => category switch
    {
        "attention" => Attention,
        "replies"   => Replies,
        "audit"     => Audit,
        _           => Results,
    };

    internal Webhook Copy() => (Webhook)MemberwiseClone();
}

/// <summary>One attempt to deliver a notification to a webhook.</summary>
public sealed record WebhookDelivery(DateTimeOffset At, string Event, int? Status, string? Error)
{
    public bool Succeeded => Error is null && Status is >= 200 and < 300;
}

/// <summary>Which headers a webhook may add: an <c>Authorization</c> or API key, but nothing the request itself depends on.</summary>
public static class WebhookHeaders
{
    public const int Max = 10;
    public const int MaxValue = 4096;

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Transfer-Encoding", "Upgrade", "Expect", "TE", "Trailer", "Keep-Alive", "Proxy-Connection",
        "Proxy-Authorization", "User-Agent", "webhook-id", "webhook-timestamp", "webhook-signature",
    };

    /// <summary>Why this header can't be added, or null.</summary>
    public static string? Problem(string? name, string? value)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name)) return "Give the header a name.";
        if (!name.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c))) return $"\"{name}\" isn't a header name.";
        if (Reserved.Contains(name) || name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
            return $"{name} is set by the server and can't be changed.";
        if (string.IsNullOrEmpty(value)) return "Give the header a value.";
        if (value.Length > MaxValue) return $"A header's value can be at most {MaxValue} characters.";
        if (value.Any(c => c is '\r' or '\n' or '\0')) return "A header's value can't contain line breaks.";
        return null;
    }
}
