using System.Globalization;
using System.IO.Compression;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Audit;

/// <summary><c>/audit/export</c>: the audit logs, as the Audit page filters them, as CSV, JSONL or a zip of the logs as written. Admins only.</summary>
public static class AuditEndpoints
{
    public static void MapAuditEndpoints(this WebApplication app)
    {
        app.MapGet("/audit/export", async (HttpContext http, ServerAudit audit, AuditSources finder, UserStore users, string? format) =>
        {
            if (users.Find(http.User.FindFirstValue(ClaimTypes.NameIdentifier)) is not { IsAdmin: true } me) return Results.Forbid();
            var kind  = format?.ToLowerInvariant() switch { "csv" => "csv", "zip" => "zip", _ => "jsonl" };
            var query = AuditQuery.Parse(key => http.Request.Query[key].FirstOrDefault());
            var ct    = http.RequestAborted;
            var sources = (await finder.AllAsync(me, ct)).Where(s => query.Source is not { Length: > 0 } id || s.Id == id).ToList();

            audit.Record(AuditEvents.Audit, AuditEvents.Exported, AuditActor.Of(me, "web", AuditActor.AddressOf(http)), null,
                kind == "zip"
                    ? $"the logs as written (zip), {(query.Source is { } one ? "only " + one : "every log")}"
                    : $"{kind.ToUpperInvariant()}, {(query.IsEmpty ? "every log" : "filtered: " + query.ToQueryString())}");

            var name = $"fuseraft-audit-{DateTime.UtcNow:yyyyMMdd-HHmmss}.{kind}";
            http.Response.ContentType = kind switch
            {
                "csv" => "text/csv; charset=utf-8",
                "zip" => "application/zip",
                _     => "application/x-ndjson; charset=utf-8",
            };
            http.Response.Headers.ContentDisposition = $"attachment; filename=\"{name}\"";

            if (kind == "zip")
            {
                await WriteZipAsync(http.Response.Body, sources, ct);
                return Results.Empty;
            }

            await using var writer = new StreamWriter(http.Response.Body, new UTF8Encoding(false));
            // One log on this server: its lines as written, which check as a chain when nothing else is filtered.
            if (kind == "jsonl" && sources is [var single] && single.Written() is { } written && query.Source is not null)
            {
                var only = query with { Source = null };
                foreach (var line in written)
                    if (only.IsEmpty || Row(single, line) is { } row && only.Matches(row))
                        await writer.WriteAsync(line + "\n");
                return Results.Empty;
            }
            if (kind == "csv") await writer.WriteAsync(CsvHeader);
            var timeline = new AuditTimeline(sources, query);
            do
            {
                foreach (var row in await timeline.NextAsync(1000, ct))
                    await writer.WriteAsync(kind == "csv" ? CsvRow(row) : JsonSerializer.Serialize(row, RowJson) + "\n");
            }
            while (timeline.More);
            return Results.Empty;
        }).RequireAuthorization(p => p.RequireRole(UserClaims.AdminRole));
    }

    private static readonly JsonSerializerOptions RowJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private static AuditRow? Row(IAuditSource source, string line)
    {
        try
        {
            if (source is ServerAuditSource)
                return JsonSerializer.Deserialize<ServerAuditEntry>(line, RowJson) is { } e ? AuditRow.Of(e, source.Id, source.Label) : null;
            return JsonSerializer.Deserialize<Models.WireBotAuditEntry>(line, RowJson) is { } b && source is BotFileAuditSource bot
                ? AuditRow.Of(b, source.Id, source.Label, bot.Bot) : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Every log on this server among <paramref name="sources"/>, whole and as written, a README saying what's in it, and <c>verify.py</c>.</summary>
    internal static async Task WriteZipAsync(Stream output, IReadOnlyList<IAuditSource> sources, CancellationToken ct)
    {
        // The response can't seek, and ZipArchive writes each entry's size after it, so it's built first.
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var readme = new StringBuilder("""
                fuseraft audit logs, as written

                Each .jsonl file is one log, whole. Check them with Python 3, nothing else needed:

                    python3 verify.py *.jsonl bots/*.jsonl

                Each line carries the SHA-256 of the one before it, so an edited, removed or reordered line fails.
                The head printed for each is its last line's hash: keep it, and a later copy that no longer contains
                that line was cut short or rewritten.


                """);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in sources)
            {
                if (source.Files is not { } files)
                {
                    readme.Append(CultureInfo.InvariantCulture, $"Not included: {source.Label}, on another machine. Export it there with `fuseraft bot audit`.\n");
                    continue;
                }
                var name = source is ServerAuditSource ? "server.jsonl" : $"bots/{FileName(source.Id)}.jsonl";
                for (var n = 2; !names.Add(name); n++) name = $"bots/{FileName(source.Id)}-{n}.jsonl";
                var check = await source.CheckAsync(ct);
                readme.Append(CultureInfo.InvariantCulture,
                    $"{name}: {source.Label}; {check.Check.Lines} lines, {(check.Check.Intact ? "intact" : "NOT intact: " + check.Check.Problem)}{(check.Check.Head is { } h ? ", head " + h : "")}\n");
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                await using var to = entry.Open();
                foreach (var file in files.Where(File.Exists))
                {
                    await using var from = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    await from.CopyToAsync(to, ct);
                }
            }
            await Text(zip, "README.txt", readme.ToString());
            await Text(zip, "verify.py", VerifyScript);
        }
        buffer.Position = 0;
        await buffer.CopyToAsync(output, ct);

        static async Task Text(ZipArchive zip, string name, string text)
        {
            await using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            await w.WriteAsync(text);
        }
    }

    private static string FileName(string id) =>
        string.Concat((id.StartsWith("bot:", StringComparison.Ordinal) ? id[4..] : id).Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' ? c : '_'));

    /// <summary>The check script shipped in a zip export and printed in the accounts guide; a test keeps the two the same.</summary>
    // Normalized, since a Windows checkout gives this source file CRLF line endings.
    public static readonly string VerifyScript = """
        import hashlib, json, sys

        # python3 verify.py [--expect=HEAD ...] LOG.jsonl ...
        # Give a server log's files oldest first (audit-*.jsonl, then audit.jsonl): they're checked as one chain.
        args = sys.argv[1:]
        expect = [a[9:].lower() for a in args if a.startswith("--expect=")]
        logs = {p: [l.rstrip("\n") for l in open(p, encoding="utf-8") if l.strip()] for p in args if not p.startswith("--expect=")}
        pruned = set()
        for lines in logs.values():
            for line in lines:
                if '"event":"pruned"' in line:
                    e = json.loads(line)
                    pruned.add((e["prunedTo"], e["prunedHead"]))
        failed, seen, last = False, [], None
        for path, lines in logs.items():
            first = json.loads(lines[0]) if lines else {"seq": 1}
            start = (first["seq"] - 1, first.get("prev"))
            if first["seq"] == 1:
                seq, prev = 0, "0" * 64
            elif start == last or start in pruned:
                seq, prev = start
            else:
                print(f"{path}: starts at line {first['seq']} and nothing says the lines before were deleted: it was cut short")
                failed = True
                continue
            for n, line in enumerate(lines, 1):
                at = line.rindex(',"hash":"')
                entry, stated = json.loads(line), line[at + 9:-2]
                ok = (hashlib.sha256((line[:at] + "}").encode()).hexdigest() == stated == entry["hash"]
                      and entry["prev"] == prev and entry["seq"] == seq + 1)
                if not ok:
                    print(f"{path}: line {n}: the log was edited here")
                    failed = True
                    break
                prev, seq = stated, entry["seq"]
                seen.append(stated)
            else:
                print(f"{path}: to line {seq}, intact; head {prev[:12]}")
                last = (seq, prev)
        for head in expect:
            if len(head) >= 12 and any(h.startswith(head) for h in seen):
                print(f"head {head[:12]}: found")
            else:
                print(f"head {head[:12]}: not found, so the log was cut short or rewritten since it was taken")
                failed = True
        sys.exit(1 if failed else 0)

        """.ReplaceLineEndings("\n");

    internal const string CsvHeader = "seq,at,log,category,event,outcome,actor,via,address,target,detail,scope,hash\r\n";

    internal static string CsvRow(AuditRow e)
    {
        string[] cells =
        [
            e.Seq.ToString(CultureInfo.InvariantCulture), e.At.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            e.Source, e.Category, e.Event, e.Outcome, e.Actor ?? "", e.Via ?? "", e.Address ?? "", e.Target ?? "", e.Detail ?? "", e.Scope ?? "", e.Hash,
        ];
        return string.Join(',', cells.Select(Cell)) + "\r\n";
    }

    // A spreadsheet runs a cell starting with = + - @ as a formula, and the log holds text anyone could type, such as a
    // name tried at sign-in, so such a cell is opened with a quote mark.
    private static string Cell(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r') value = "'" + value;
        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
