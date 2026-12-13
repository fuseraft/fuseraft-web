using fuseraft.Web.Services.Audit;

namespace FuseraftWeb.Tests;

public sealed class AuditChainTests
{
    // Written by the CLI's BotAudit.Append (fuseraft 1.46), so a change to either side's chain fails here.
    private static readonly string[] CliLog =
    [
        """{"seq":1,"at":"1970-01-01T00:01:00+00:00","event":"allowed","request":{"kind":"shell_command","subject":"echo 1"},"rule":"allow: shell: echo","prev":"0000000000000000000000000000000000000000000000000000000000000000","hash":"d02e8b8f4692313fe32d84a01fd61299c6dc9b80bb73073700c98eedef7acf0c"}""",
        """{"seq":2,"at":"1970-01-01T00:02:00+00:00","event":"allowed","request":{"kind":"shell_command","subject":"echo 2"},"rule":"allow: shell: echo","prev":"d02e8b8f4692313fe32d84a01fd61299c6dc9b80bb73073700c98eedef7acf0c","hash":"545eed94edf877f6913219ed1e9700d75b4549aea802d9c3d4d76efe684cdb4a"}""",
        """{"seq":3,"at":"1970-01-01T00:03:00+00:00","event":"allowed","request":{"kind":"shell_command","subject":"echo 3"},"rule":"allow: shell: echo","prev":"545eed94edf877f6913219ed1e9700d75b4549aea802d9c3d4d76efe684cdb4a","hash":"04106c16d9ce7a7ab1b6cef56448a952f0479ca453cdf95154a72192f7d9907f"}""",
    ];

    private const string CliHead = "04106c16d9ce7a7ab1b6cef56448a952f0479ca453cdf95154a72192f7d9907f";

    [Fact]
    public void A_log_the_CLI_wrote_checks_out()
    {
        var check = AuditChain.Verify(CliLog);

        Assert.True(check.Intact, check.Problem);
        Assert.Equal((3, CliHead), (check.Lines, check.Head));
        Assert.True(AuditChain.Verify(CliLog, expectedHead: CliHead[..12]).Intact);
    }

    [Fact]
    public void Sealing_the_CLIs_first_line_gives_the_CLIs_hash()
    {
        var body = CliLog[0][..CliLog[0].LastIndexOf(",\"hash\":\"", StringComparison.Ordinal)] + ",\"hash\":\"\"}";

        Assert.Equal(CliLog[0], AuditChain.Seal(body).Line);
    }

    [Fact]
    public void An_edited_line_is_found()
    {
        string[] lines = [CliLog[0], CliLog[1].Replace("echo 2", "rm -rf"), CliLog[2]];

        var check = AuditChain.Verify(lines);

        Assert.False(check.Intact);
        Assert.Contains("Line 2 is a line that was changed", check.Problem);
        Assert.Equal(1, check.Lines);
    }

    [Fact]
    public void A_removed_line_is_found()
    {
        var check = AuditChain.Verify([CliLog[0], CliLog[2]]);

        Assert.Contains("Line 2 is a line missing", check.Problem);
    }

    [Fact]
    public void A_log_cut_short_passes_the_chain_but_not_the_expected_head()
    {
        Assert.True(AuditChain.Verify(CliLog[..2]).Intact);

        var check = AuditChain.Verify(CliLog[..2], expectedHead: CliHead[..12]);

        Assert.False(check.Intact);
        Assert.Contains("cut short or rewritten", check.Problem);
    }

    [Fact]
    public void Lines_with_no_hash_or_no_JSON_are_found()
    {
        Assert.Contains("no hash", AuditChain.Verify(["""{"seq":1}"""]).Problem);
        Assert.Contains("isn't JSON", AuditChain.Verify(["""{"seq":1,"hash":"x"}garbage"}"""]).Problem);
        Assert.Contains("an empty line", AuditChain.Verify([CliLog[0], ""]).Problem);
    }
}
