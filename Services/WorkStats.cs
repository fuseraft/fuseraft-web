using fuseraft.Web.Models;

namespace fuseraft.Web.Services;

/// <summary>What the work console counts: how much is moving, what waits on people, and what done work cost.</summary>
public sealed record WorkStats(int InFlight, int Queued, int Waiting, int Done, int Failed, long TokensPerDone, TimeSpan? MedianToDone, double ReworkRate)
{
    public static WorkStats Of(IReadOnlyList<WireWorkItem> items)
    {
        var done = items.Where(i => i.State == "done").ToList();
        var times = done.Select(i => i.UpdatedAt - i.CreatedAt).Order().ToList();
        return new WorkStats(
            items.Count(i => i.IsActive),
            items.Count(i => i.State == "queued"),
            items.Count(i => i.Waiting),
            done.Count,
            items.Count(i => i.State == "failed"),
            done.Count == 0 ? 0 : done.Sum(i => i.Tokens) / done.Count,
            times.Count == 0 ? null : times[times.Count / 2],
            done.Count == 0 ? 0 : (double)done.Count(i => i.Returns > 0) / done.Count);
    }

    /// <summary>A duration as people say it: 40s, 12m, 3h 5m, 2d 4h.</summary>
    public static string Span(TimeSpan t) =>
        t.TotalMinutes < 1 ? $"{(int)t.TotalSeconds}s"
        : t.TotalHours < 1 ? $"{(int)t.TotalMinutes}m"
        : t.TotalDays < 1 ? $"{(int)t.TotalHours}h {t.Minutes}m"
        : $"{(int)t.TotalDays}d {t.Hours}h";

    /// <summary>A token count, short: 820, 14k, 1.2M.</summary>
    /// <summary>Who queued an item: a trigger's source key (<c>bot:trigger:id</c>) reads as its bot.</summary>
    public static string SourceLabel(string source)
    {
        var colon = source.IndexOf(':');
        return colon > 0 ? source[..colon] : source;
    }

    public static string Tokens(long n) =>
        n < 1_000 ? n.ToString(System.Globalization.CultureInfo.InvariantCulture)
        : n < 1_000_000 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{n / 1000.0:0.#}k")
        : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{n / 1_000_000.0:0.#}M");

    public static string StateLabel(string state) => state switch
    {
        "waitingOnPerson" => "waiting on a person",
        "inReview"        => "in review",
        _                 => state,
    };

    public static string StateBadge(string state) => state switch
    {
        "done"            => "badge-ok",
        "failed"          => "badge-err",
        "waitingOnPerson" => "badge-warn",
        "queued" or "cancelled" => "badge-muted",
        _                 => "badge-blue",
    };
}
