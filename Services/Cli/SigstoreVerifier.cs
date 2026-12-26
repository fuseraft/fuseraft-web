using System.Formats.Asn1;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace fuseraft.Web.Services.Cli;

/// <summary>Why a fuseraft CLI release couldn't be installed, in words an admin can act on.</summary>
public sealed class CliUpdateException(string message) : Exception(message);

/// <summary>
/// Sigstore's trust root (<c>trusted_root.json</c>): the Fulcio CAs that issue signing certificates and the Rekor logs
/// that record signatures, each with the time it was in use. The public one is built in; an operator can give a newer
/// file with <c>Fuseraft:Cli:TrustedRoot</c>.
/// </summary>
public sealed class SigstoreTrustRoot
{
    /// <summary>A CA's certificates, the issuing one first and the self-signed root last.</summary>
    public sealed record Authority(X509Certificate2[] Chain, DateTimeOffset Start, DateTimeOffset? End);

    /// <summary>A transparency log's key, by its ID (the hex SHA-256 of the key).</summary>
    public sealed record Log(string KeyIdHex, byte[] PublicKey, string KeyDetails, DateTimeOffset Start, DateTimeOffset? End);

    public required IReadOnlyList<Authority> Authorities { get; init; }
    public required IReadOnlyList<Log> Logs { get; init; }

    private static readonly Lazy<SigstoreTrustRoot> BuiltIn = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("sigstore-trusted-root.json")
            ?? throw new InvalidOperationException("The built-in Sigstore trust root is missing from this build.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    });

    /// <summary>The public-good Sigstore trust root this build shipped with.</summary>
    public static SigstoreTrustRoot Public => BuiltIn.Value;

    public static SigstoreTrustRoot Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var authorities = new List<Authority>();
        foreach (var ca in Items(root, "certificateAuthorities"))
        {
            var chain = Items(ca.GetProperty("certChain"), "certificates")
                .Select(c => X509CertificateLoader.LoadCertificate(Convert.FromBase64String(c.GetProperty("rawBytes").GetString()!)))
                .ToArray();
            var (start, end) = ValidFor(ca);
            if (chain.Length > 0) authorities.Add(new(chain, start, end));
        }
        var logs = new List<Log>();
        foreach (var tlog in Items(root, "tlogs"))
        {
            var key = tlog.GetProperty("publicKey");
            var (start, end) = ValidFor(key);
            logs.Add(new(
                Convert.ToHexStringLower(Convert.FromBase64String(tlog.GetProperty("logId").GetProperty("keyId").GetString()!)),
                Convert.FromBase64String(key.GetProperty("rawBytes").GetString()!),
                key.TryGetProperty("keyDetails", out var d) ? d.GetString() ?? "" : "",
                start, end));
        }
        return new() { Authorities = authorities, Logs = logs };
    }

    private static IEnumerable<JsonElement> Items(JsonElement e, string name) =>
        e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];

    private static (DateTimeOffset Start, DateTimeOffset? End) ValidFor(JsonElement e)
    {
        if (!e.TryGetProperty("validFor", out var v)) return (DateTimeOffset.MinValue, null);
        var start = v.TryGetProperty("start", out var s) ? DateTimeOffset.Parse(s.GetString()!) : DateTimeOffset.MinValue;
        DateTimeOffset? end = v.TryGetProperty("end", out var x) ? DateTimeOffset.Parse(x.GetString()!) : null;
        return (start, end);
    }
}

/// <summary>
/// Checks a Sigstore keyless signature over a release's <c>SHA256SUMS</c>, as <c>cosign verify-blob</c> would with
/// <c>--certificate-identity-regexp</c> and <c>--certificate-oidc-issuer</c>: the certificate chains to a Fulcio CA in
/// use when it was logged, names the repository's workflow run for the release's tag and GitHub's token issuer, signs
/// these exact bytes, and was recorded in a Rekor log whose signed entry timestamp checks out and matches it.
/// Reads cosign's <c>--bundle</c> file and Sigstore bundles (v0.1–v0.3) that carry a signed entry timestamp.
/// </summary>
public static class SigstoreVerifier
{
    public const string GitHubIssuer = "https://token.actions.githubusercontent.com";
    private const string IssuerV2Oid = "1.3.6.1.4.1.57264.1.8";
    private const string IssuerV1Oid = "1.3.6.1.4.1.57264.1.1";
    private const string CodeSigningOid = "1.3.6.1.5.5.7.3.3";

    private sealed record Parsed(X509Certificate2 Leaf, byte[] Signature, string Body, long IntegratedTime, long LogIndex,
        string LogIdHex, byte[]? SignedEntryTimestamp);

    /// <summary>
    /// Throws <see cref="CliUpdateException"/> unless <paramref name="bundleJson"/> is a valid signature of
    /// <paramref name="artifact"/> by a workflow in <paramref name="repository"/> (<c>owner/name</c>) run for
    /// <paramref name="tag"/>. Returns when it was signed.
    /// </summary>
    public static DateTimeOffset Verify(byte[] artifact, string bundleJson, SigstoreTrustRoot root, string repository, string tag)
    {
        var b = Parse(bundleJson);
        var signedAt = DateTimeOffset.FromUnixTimeSeconds(b.IntegratedTime);

        if (signedAt < b.Leaf.NotBefore.ToUniversalTime() || signedAt > b.Leaf.NotAfter.ToUniversalTime())
            throw Fail("it was logged outside its certificate's lifetime");
        CheckChain(b.Leaf, root, signedAt);
        CheckIdentity(b.Leaf, repository, tag);
        CheckSignature(b.Leaf, artifact, b.Signature);
        CheckLogEntry(b, root, signedAt);
        CheckBody(b, artifact);
        return signedAt;
    }

    private static CliUpdateException Fail(string why) => new($"The release's signature doesn't check out: {why}.");

    private static Parsed Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            return r.TryGetProperty("mediaType", out var mt) && mt.GetString()?.StartsWith("application/vnd.dev.sigstore.bundle", StringComparison.Ordinal) == true
                ? ParseBundle(r)
                : ParseCosign(r);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or KeyNotFoundException or InvalidOperationException or CryptographicException)
        {
            throw Fail($"its signature file can't be read ({ex.Message})");
        }
    }

    /// <summary>cosign's own <c>--bundle</c> file: base64Signature, cert (base64 PEM), rekorBundle.</summary>
    private static Parsed ParseCosign(JsonElement r)
    {
        var pem = Encoding.UTF8.GetString(Convert.FromBase64String(r.GetProperty("cert").GetString()!));
        var rekor = r.GetProperty("rekorBundle");
        var payload = rekor.GetProperty("Payload");
        return new(
            X509Certificate2.CreateFromPem(pem),
            Convert.FromBase64String(r.GetProperty("base64Signature").GetString()!),
            payload.GetProperty("body").GetString()!,
            payload.GetProperty("integratedTime").GetInt64(),
            payload.GetProperty("logIndex").GetInt64(),
            payload.GetProperty("logID").GetString()!.ToLowerInvariant(),
            Convert.FromBase64String(rekor.GetProperty("SignedEntryTimestamp").GetString()!));
    }

    /// <summary>A Sigstore bundle with a message signature; Rekor v2 entries, which have no signed timestamp, aren't read.</summary>
    private static Parsed ParseBundle(JsonElement r)
    {
        if (!r.TryGetProperty("messageSignature", out var ms))
            throw Fail("it signs an attestation, not the file itself");
        var vm = r.GetProperty("verificationMaterial");
        var certB64 = vm.TryGetProperty("certificate", out var c)
            ? c.GetProperty("rawBytes").GetString()!
            : vm.GetProperty("x509CertificateChain").GetProperty("certificates")[0].GetProperty("rawBytes").GetString()!;
        var entry = vm.GetProperty("tlogEntries")[0];
        byte[]? set = entry.TryGetProperty("inclusionPromise", out var p)
            ? Convert.FromBase64String(p.GetProperty("signedEntryTimestamp").GetString()!)
            : null;
        return new(
            X509CertificateLoader.LoadCertificate(Convert.FromBase64String(certB64)),
            Convert.FromBase64String(ms.GetProperty("signature").GetString()!),
            entry.GetProperty("canonicalizedBody").GetString()!,
            long.Parse(entry.GetProperty("integratedTime").GetString()!),
            long.Parse(entry.GetProperty("logIndex").GetString()!),
            Convert.ToHexStringLower(Convert.FromBase64String(entry.GetProperty("logId").GetProperty("keyId").GetString()!)),
            set);
    }

    private static void CheckChain(X509Certificate2 leaf, SigstoreTrustRoot root, DateTimeOffset signedAt)
    {
        foreach (var ca in root.Authorities.Where(a => a.Start <= signedAt && (a.End is null || signedAt <= a.End)))
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(ca.Chain[^1]);
            foreach (var issuer in ca.Chain[..^1]) chain.ChainPolicy.ExtraStore.Add(issuer);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.VerificationTime = signedAt.UtcDateTime;
            chain.ChainPolicy.ApplicationPolicy.Add(new Oid(CodeSigningOid));
            if (chain.Build(leaf)) return;
        }
        throw Fail("its certificate wasn't issued by a Sigstore CA in use when it was signed");
    }

    private static void CheckIdentity(X509Certificate2 leaf, string repository, string tag)
    {
        var issuer = Extension(leaf, IssuerV2Oid, utf8String: true) ?? Extension(leaf, IssuerV1Oid, utf8String: false);
        if (issuer != GitHubIssuer)
            throw Fail($"its certificate came from {issuer ?? "an unknown issuer"}, not GitHub Actions");
        var prefix = $"https://github.com/{repository}/.github/workflows/";
        var suffix = $"@refs/tags/{tag}";
        var uris = SubjectUris(leaf).ToList();
        if (!uris.Any(u => u.StartsWith(prefix, StringComparison.Ordinal) && u.EndsWith(suffix, StringComparison.Ordinal)))
            throw Fail($"it was signed by {uris.FirstOrDefault() ?? "an unnamed identity"}, not {repository}'s release workflow for {tag}");
    }

    private static void CheckSignature(X509Certificate2 leaf, byte[] artifact, byte[] signature)
    {
        using var key = leaf.GetECDsaPublicKey() ?? throw Fail("its certificate's key isn't an ECDSA key");
        if (!key.VerifyData(artifact, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            throw Fail("the signature doesn't match SHA256SUMS");
    }

    private static void CheckLogEntry(Parsed b, SigstoreTrustRoot root, DateTimeOffset signedAt)
    {
        if (b.SignedEntryTimestamp is null)
            throw Fail("its transparency log entry has no signed timestamp, which this fuseraft Command can't check yet (Rekor v2)");
        var log = root.Logs.FirstOrDefault(l => l.KeyIdHex == b.LogIdHex)
            ?? throw Fail("it was recorded in a transparency log this server doesn't know");
        if (signedAt < log.Start || (log.End is { } end && signedAt > end))
            throw Fail("its transparency log wasn't in use when it was signed");
        if (log.KeyDetails != "PKIX_ECDSA_P256_SHA_256")
            throw Fail($"its transparency log's key ({log.KeyDetails}) isn't one this server can check");
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(log.PublicKey, out _);
        // Rekor signs the entry's canonical JSON: keys sorted, no spaces.
        var canonical = $"{{\"body\":\"{b.Body}\",\"integratedTime\":{b.IntegratedTime},\"logID\":\"{b.LogIdHex}\",\"logIndex\":{b.LogIndex}}}";
        if (!key.VerifyData(Encoding.UTF8.GetBytes(canonical), b.SignedEntryTimestamp, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            throw Fail("its transparency log timestamp isn't signed by the log");
    }

    /// <summary>The log entry is for this signature, by this certificate, over these bytes.</summary>
    private static void CheckBody(Parsed b, byte[] artifact)
    {
        JsonElement spec;
        string kind;
        try
        {
            using var doc = JsonDocument.Parse(Convert.FromBase64String(b.Body));
            kind = doc.RootElement.GetProperty("kind").GetString() ?? "";
            spec = doc.RootElement.GetProperty("spec").Clone();
        }
        catch (Exception ex) when (ex is JsonException or FormatException or KeyNotFoundException)
        {
            throw Fail("its transparency log entry can't be read");
        }
        if (kind != "hashedrekord") throw Fail($"its transparency log entry is a {kind}, not a signed file");
        var hash = spec.GetProperty("data").GetProperty("hash");
        if (hash.GetProperty("algorithm").GetString() != "sha256" ||
            !string.Equals(hash.GetProperty("value").GetString(), Convert.ToHexStringLower(SHA256.HashData(artifact)), StringComparison.OrdinalIgnoreCase))
            throw Fail("its transparency log entry is for a different file");
        var sig = spec.GetProperty("signature");
        if (!Convert.FromBase64String(sig.GetProperty("content").GetString()!).AsSpan().SequenceEqual(b.Signature))
            throw Fail("its transparency log entry records a different signature");
        var loggedPem = Encoding.UTF8.GetString(Convert.FromBase64String(sig.GetProperty("publicKey").GetProperty("content").GetString()!));
        using var logged = X509Certificate2.CreateFromPem(loggedPem);
        if (!logged.RawData.AsSpan().SequenceEqual(b.Leaf.RawData))
            throw Fail("its transparency log entry records a different certificate");
    }

    /// <summary>A Fulcio extension's text: DER UTF8String in the newer OIDs, raw bytes in the older.</summary>
    private static string? Extension(X509Certificate2 cert, string oid, bool utf8String)
    {
        if (cert.Extensions[oid] is not { } ext) return null;
        if (!utf8String) return Encoding.UTF8.GetString(ext.RawData);
        try { return new AsnReader(ext.RawData, AsnEncodingRules.DER).ReadCharacterString(UniversalTagNumber.UTF8String); }
        catch (AsnContentException) { return null; }
    }

    /// <summary>The URIs in the certificate's subject alternative names.</summary>
    internal static IEnumerable<string> SubjectUris(X509Certificate2 cert)
    {
        if (cert.Extensions["2.5.29.17"] is not { } ext) yield break;
        var names = new AsnReader(ext.RawData, AsnEncodingRules.DER).ReadSequence();
        var uri = new Asn1Tag(TagClass.ContextSpecific, 6);
        while (names.HasData)
        {
            if (names.PeekTag() == uri) yield return names.ReadCharacterString(UniversalTagNumber.IA5String, uri);
            else names.ReadEncodedValue();
        }
    }
}
