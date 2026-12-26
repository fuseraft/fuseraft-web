using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using fuseraft.Web.Services.Cli;

namespace FuseraftWeb.Tests;

/// <summary>Against fuseraft-cli v1.55.2's real SHA256SUMS and the bundle its release workflow signed it with.</summary>
public class SigstoreVerifierTests
{
    private static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "TestData", "cli-1.55.2");
    private static byte[] Sums => File.ReadAllBytes(Path.Combine(Dir, "SHA256SUMS"));
    private static string Bundle => File.ReadAllText(Path.Combine(Dir, "SHA256SUMS.sigstore.json"));
    private const string Repo = "fuseraft/fuseraft-cli";

    private static void Refused(string because, byte[] sums, string bundle, string repo = Repo, string tag = "v1.55.2",
        SigstoreTrustRoot? root = null)
    {
        var ex = Assert.Throws<CliUpdateException>(() => SigstoreVerifier.Verify(sums, bundle, root ?? SigstoreTrustRoot.Public, repo, tag));
        Assert.Contains(because, ex.Message);
    }

    private static string Edit(Action<JsonNode> change)
    {
        var node = JsonNode.Parse(Bundle)!;
        change(node);
        return node.ToJsonString();
    }

    [Fact]
    public void TheRealRelease_Verifies()
    {
        var signedAt = SigstoreVerifier.Verify(Sums, Bundle, SigstoreTrustRoot.Public, Repo, "v1.55.2");

        Assert.Equal(2026, signedAt.Year);
    }

    [Fact]
    public void ChangedSums_AreRefused()
    {
        var sums = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Sums).Replace("f6435edc", "00000000"));

        Refused("doesn't match SHA256SUMS", sums, Bundle);
    }

    [Fact]
    public void AnotherTag_IsRefused() => Refused("release workflow for v1.55.3", Sums, Bundle, tag: "v1.55.3");

    [Fact]
    public void AnotherRepository_IsRefused() => Refused("not someone/fuseraft-cli's", Sums, Bundle, repo: "someone/fuseraft-cli");

    [Fact]
    public void AMovedTimestamp_IsRefused()
    {
        var bundle = Edit(n => n["rekorBundle"]!["Payload"]!["integratedTime"] = n["rekorBundle"]!["Payload"]!["integratedTime"]!.GetValue<long>() + 1);

        Refused("timestamp isn't signed by the log", Sums, bundle);
    }

    [Fact]
    public void AnUnknownLog_IsRefused()
    {
        var bundle = Edit(n => n["rekorBundle"]!["Payload"]!["logID"] = new string('0', 64));

        Refused("a transparency log this server doesn't know", Sums, bundle);
    }

    [Fact]
    public void ATrustRootWithoutItsCa_IsRefused()
    {
        var root = new SigstoreTrustRoot { Authorities = [], Logs = SigstoreTrustRoot.Public.Logs };

        Refused("wasn't issued by a Sigstore CA", Sums, Bundle, root: root);
    }

    [Fact]
    public void ACertificateFromElsewhere_IsRefused()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=fake", key, HashAlgorithmName.SHA256);
        using var fake = req.CreateSelfSigned(DateTimeOffset.UnixEpoch, DateTimeOffset.UtcNow.AddYears(10));
        var bundle = Edit(n => n["cert"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(fake.ExportCertificatePem())));

        Refused("wasn't issued by a Sigstore CA", Sums, bundle);
    }

    [Fact]
    public void Garbage_IsRefusedReadably() => Refused("can't be read", Sums, "{\"nope\":1}");

    [Fact]
    public void TheSameEntryInSigstoreBundleForm_Verifies()
    {
        var c = JsonNode.Parse(Bundle)!;
        var payload = c["rekorBundle"]!["Payload"]!;
        var certDer = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(
            Encoding.UTF8.GetString(Convert.FromBase64String(c["cert"]!.GetValue<string>()))).RawData;
        var bundle = new JsonObject
        {
            ["mediaType"] = "application/vnd.dev.sigstore.bundle.v0.3+json",
            ["verificationMaterial"] = new JsonObject
            {
                ["certificate"] = new JsonObject { ["rawBytes"] = Convert.ToBase64String(certDer) },
                ["tlogEntries"] = new JsonArray(new JsonObject
                {
                    ["logIndex"] = payload["logIndex"]!.GetValue<long>().ToString(),
                    ["logId"] = new JsonObject { ["keyId"] = Convert.ToBase64String(Convert.FromHexString(payload["logID"]!.GetValue<string>())) },
                    ["integratedTime"] = payload["integratedTime"]!.GetValue<long>().ToString(),
                    ["inclusionPromise"] = new JsonObject { ["signedEntryTimestamp"] = c["rekorBundle"]!["SignedEntryTimestamp"]!.GetValue<string>() },
                    ["canonicalizedBody"] = payload["body"]!.GetValue<string>(),
                }),
            },
            ["messageSignature"] = new JsonObject
            {
                ["messageDigest"] = new JsonObject { ["algorithm"] = "SHA2_256", ["digest"] = Convert.ToBase64String(SHA256.HashData(Sums)) },
                ["signature"] = c["base64Signature"]!.GetValue<string>(),
            },
        }.ToJsonString();

        SigstoreVerifier.Verify(Sums, bundle, SigstoreTrustRoot.Public, Repo, "v1.55.2");
    }

    [Fact]
    public void ABundleWithoutASignedTimestamp_SaysWhy()
    {
        var bundle = """
            {"mediaType":"application/vnd.dev.sigstore.bundle.v0.3+json","verificationMaterial":{"certificate":{"rawBytes":"%C%"},
             "tlogEntries":[{"logIndex":"1","logId":{"keyId":"AA=="},"integratedTime":"1798236640","canonicalizedBody":"e30="}]},
             "messageSignature":{"signature":"AA=="}}
            """;
        var c = JsonNode.Parse(Bundle)!;
        var der = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(
            Encoding.UTF8.GetString(Convert.FromBase64String(c["cert"]!.GetValue<string>()))).RawData;

        Refused("can't check yet (Rekor v2)", Sums, bundle.Replace("%C%", Convert.ToBase64String(der)).Replace("\"AA==\"}}", $"\"{c["base64Signature"]}\"}}}}"));
    }

    [Fact]
    public void ThePublicTrustRoot_HasFulcioAndRekor()
    {
        Assert.NotEmpty(SigstoreTrustRoot.Public.Authorities);
        Assert.Contains(SigstoreTrustRoot.Public.Logs, l => l.KeyDetails == "PKIX_ECDSA_P256_SHA_256");
    }

    [Fact]
    public void SubjectUris_ReadsTheWorkflowIdentity()
    {
        var c = JsonNode.Parse(Bundle)!;
        using var leaf = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(
            Encoding.UTF8.GetString(Convert.FromBase64String(c["cert"]!.GetValue<string>())));

        Assert.Equal(["https://github.com/fuseraft/fuseraft-cli/.github/workflows/ci.yml@refs/tags/v1.55.2"], SigstoreVerifier.SubjectUris(leaf));
    }
}
