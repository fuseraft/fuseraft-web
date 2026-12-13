using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using fuseraft.Web.Models;

namespace fuseraft.Web.Services.Audit;

/// <summary>
/// The hash chain fuseraft's bot audit logs use (<c>BotAudit</c> in the CLI), so one check works for those and for this
/// server's own log. Each JSONL line ends with <c>"prev"</c> and <c>"hash"</c>: the hash is the SHA-256 of the line as
/// written without its own hash field, and <c>prev</c> is the line before's hash (all zeroes for the first).
/// </summary>
public static class AuditChain
{
    public const string Genesis = "0000000000000000000000000000000000000000000000000000000000000000";

    private const string HashField = ",\"hash\":\"";

    /// <summary>Seals a serialized entry whose last property is an empty <c>hash</c>: the line to write, and its hash.</summary>
    public static (string Line, string Hash) Seal(string body)
    {
        const string empty = ",\"hash\":\"\"}";
        if (!body.EndsWith(empty, StringComparison.Ordinal)) throw new ArgumentException("The entry must end with an empty hash.", nameof(body));
        var unhashed = body[..^empty.Length] + "}";
        var hash     = HashOf(unhashed);
        return (unhashed[..^1] + HashField + hash + "\"}", hash);
    }

    /// <summary>
    /// Checks the chain, and with <paramref name="expectedHead"/> (at least 12 characters of a head seen earlier) that its
    /// line is still there, which catches a log cut short or rewritten from the start.
    /// </summary>
    /// <param name="start">Where the lines kept begin, when earlier ones were deleted: the line before's number and hash.</param>
    public static WireBotAuditCheck Verify(IEnumerable<string> lines, string? expectedHead = null, (long Seq, string Hash)? start = null)
    {
        var prev = start?.Hash ?? Genesis;
        long seq = start?.Seq ?? 0;
        var n = 0;
        var sawExpected = expectedHead is null;
        foreach (var raw in lines)
        {
            n++;
            if (raw.Length == 0) return Broken(n, prev, "an empty line");
            var at = raw.LastIndexOf(HashField, StringComparison.Ordinal);
            if (at < 0 || !raw.EndsWith("\"}", StringComparison.Ordinal)) return Broken(n, prev, "a line with no hash");
            var stated = raw[(at + HashField.Length)..^2];
            long lineSeq;
            string? linePrev, lineHash;
            try
            {
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                lineSeq  = root.TryGetProperty("seq", out var s) && s.TryGetInt64(out var v) ? v : -1;
                linePrev = root.TryGetProperty("prev", out var p) ? p.GetString() : null;
                lineHash = root.TryGetProperty("hash", out var h) ? h.GetString() : null;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return Broken(n, prev, "a line that isn't JSON"); }
            if (HashOf(raw[..at] + "}") != stated || lineHash != stated) return Broken(n, prev, "a line that was changed");
            if (linePrev != prev) return Broken(n, prev, "a line missing or moved before it");
            if (lineSeq != seq + 1) return Broken(n, prev, $"sequence {lineSeq} where {seq + 1} belongs");
            prev = stated;
            seq  = lineSeq;
            if (!sawExpected && expectedHead!.Length >= 12 && stated.StartsWith(expectedHead, StringComparison.OrdinalIgnoreCase)) sawExpected = true;
        }
        if (!sawExpected)
            return new WireBotAuditCheck { Intact = false, Lines = n, Head = n == 0 ? null : prev, Seq = seq,
                Problem = $"The log doesn't contain the line {Short(expectedHead!)} recorded earlier: it was cut short or rewritten." };
        return new WireBotAuditCheck { Intact = true, Lines = n, Head = n == 0 ? null : prev, Seq = seq };

        static WireBotAuditCheck Broken(int line, string prev, string what) =>
            new() { Intact = false, Lines = line - 1, Head = prev == Genesis ? null : prev, Problem = $"Line {line} is {what}: the log was edited there." };
    }

    public static string Short(string hash) => hash.Length > 12 ? hash[..12] : hash;

    public static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>
    /// Whether <paramref name="problem"/> is only that a head seen earlier is gone, which a person may accept (a bot removed
    /// and made again); a broken chain fails again until the file is put right, so it can't be.
    /// </summary>
    public static bool CanTrust(string? problem) => problem?.Contains("cut short or rewritten", StringComparison.Ordinal) == true;
}
