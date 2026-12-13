namespace fuseraft.Web.Services.Audit;

/// <summary>
/// Several audit logs as one list, newest first, a page at a time. Each log is read back from where its last shown line
/// was, so a page costs about a page from each log however long they are.
/// </summary>
public sealed class AuditTimeline(IReadOnlyList<IAuditSource> sources, AuditQuery query)
{
    private sealed class Cursor(IAuditSource source)
    {
        public IAuditSource   Source   { get; } = source;
        public Queue<AuditRow> Buffer  { get; } = new();
        public long?          Before   { get; set; }
        public bool           Done     { get; set; }
    }

    private readonly List<Cursor> _cursors =
        [.. sources.Where(s => query.Source is not { Length: > 0 } id || s.Id == id).Select(s => new Cursor(s))];

    /// <summary>Whether a later <see cref="NextAsync"/> has more to give.</summary>
    public bool More => _cursors.Any(c => c.Buffer.Count > 0 || !c.Done);

    public async Task<IReadOnlyList<AuditRow>> NextAsync(int count, CancellationToken ct = default)
    {
        await Task.WhenAll(_cursors.Where(c => !c.Done && c.Buffer.Count < count).Select(async c =>
        {
            var want = count - c.Buffer.Count + 1;
            var page = await c.Source.PageAsync(want, query.Matches, c.Before, ct);
            foreach (var row in page) c.Buffer.Enqueue(row);
            if (page.Count > 0) c.Before = page[^1].Seq;
            if (page.Count < want) c.Done = true;
        }));

        var rows = new List<AuditRow>(count);
        while (rows.Count < count)
        {
            Cursor? next = null;
            foreach (var c in _cursors)
                if (c.Buffer.TryPeek(out var head) && (next is null || Newer(head, next.Buffer.Peek()))) next = c;
            if (next is null) break;
            rows.Add(next.Buffer.Dequeue());
        }
        return rows;
    }

    private static bool Newer(AuditRow a, AuditRow b) =>
        a.At != b.At ? a.At > b.At : string.CompareOrdinal(a.SourceId, b.SourceId) is var c && c != 0 ? c < 0 : a.Seq > b.Seq;
}
