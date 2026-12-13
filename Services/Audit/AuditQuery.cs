using System.Globalization;

namespace fuseraft.Web.Services.Audit;

/// <summary>
/// A filter over the server's audit log, as the Audit page and its export take it from the query string, so a filtered
/// view can be linked and exported as shown. Dates are UTC days, inclusive.
/// </summary>
public sealed record AuditQuery
{
    public DateOnly? From     { get; init; }
    public DateOnly? To       { get; init; }
    /// <summary>Matches who did it or whom it was done to.</summary>
    public string?   Person   { get; init; }
    public string?   Category { get; init; }
    public string?   Event    { get; init; }
    /// <summary>Only what failed or was denied.</summary>
    public bool      Problems { get; init; }
    /// <summary>Text anywhere in the entry's words: event, people, target, detail, address.</summary>
    public string?   Text     { get; init; }
    /// <summary>One log, as <see cref="IAuditSource.Id"/>.</summary>
    public string?   Source   { get; init; }

    public bool IsEmpty => this == new AuditQuery();

    public bool Matches(ServerAuditEntry e) => Matches(AuditRow.Of(e));

    public bool Matches(AuditRow e)
    {
        if (Source is { Length: > 0 } s && e.SourceId != s) return false;
        if (From is { } from && e.At.UtcDateTime < from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)) return false;
        if (To is { } to && e.At.UtcDateTime >= to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)) return false;
        if (Person is { Length: > 0 } p && !Same(e.Actor, p) && !Same(e.Target, p)) return false;
        if (Category is { Length: > 0 } c && !Same(e.Category, c)) return false;
        if (Event is { Length: > 0 } v && !Same(e.Event, v)) return false;
        if (Problems && e.Outcome == "ok") return false;
        if (Text is { Length: > 0 } t &&
            !new[] { e.Event, AuditEvents.Label(e.Event), e.Actor, e.Target, e.Detail, e.Address, e.Via, e.Scope, e.Source }.Any(f => f?.Contains(t, StringComparison.OrdinalIgnoreCase) == true))
            return false;
        return true;
    }

    /// <summary>Reads the filter from query-string values; anything unreadable is left out rather than refused.</summary>
    public static AuditQuery Parse(Func<string, string?> get) => new()
    {
        From     = Day(get("from")),
        To       = Day(get("to")),
        Person   = Clean(get("person")),
        Category = Clean(get("category")),
        Event    = Clean(get("event")),
        Problems = get("problems") is "1" or "true",
        Text     = Clean(get("q")),
        Source   = Clean(get("source")),
    };

    /// <summary>The filter as a query string (without <c>?</c>), the inverse of <see cref="Parse"/>.</summary>
    public string ToQueryString()
    {
        List<string> parts = [];
        void Add(string key, string? value)
        {
            if (!string.IsNullOrEmpty(value)) parts.Add($"{key}={Uri.EscapeDataString(value)}");
        }
        Add("from", From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add("to", To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add("person", Person);
        Add("category", Category);
        Add("event", Event);
        if (Problems) Add("problems", "1");
        Add("q", Text);
        Add("source", Source);
        return string.Join('&', parts);
    }

    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static DateOnly? Day(string? s) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
