using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class TotpTests
{
    // RFC 6238 appendix B's SHA-1 secret, "12345678901234567890", in base32.
    private const string RfcSecret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    [Theory]
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1234567890, "005924")]
    [InlineData(2000000000, "279037")]
    public void Codes_match_the_RFC_test_vectors(long unixSeconds, string expected) =>
        Assert.Equal(expected, Totp.Code(RfcSecret, Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(unixSeconds))));

    [Fact]
    public void Base32_round_trips()
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes("12345678901234567890");
        Assert.Equal(RfcSecret, Totp.ToBase32(bytes));
        Assert.Equal(bytes, Totp.FromBase32(RfcSecret.ToLowerInvariant()));
        Assert.Equal(32, Totp.NewSecret().Length);
    }

    [Fact]
    public void A_code_matches_one_step_either_side_and_never_a_used_step()
    {
        var now  = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var step = Totp.StepAt(now);

        Assert.Equal(step,     Totp.Match(RfcSecret, Totp.Code(RfcSecret, step), now, lastUsed: 0));
        Assert.Equal(step - 1, Totp.Match(RfcSecret, Totp.Code(RfcSecret, step - 1), now, lastUsed: 0));
        Assert.Equal(step + 1, Totp.Match(RfcSecret, Totp.Code(RfcSecret, step + 1), now, lastUsed: 0));
        Assert.Null(Totp.Match(RfcSecret, Totp.Code(RfcSecret, step - 2), now, lastUsed: 0));
        Assert.Null(Totp.Match(RfcSecret, Totp.Code(RfcSecret, step), now, lastUsed: step));
    }

    [Theory]
    [InlineData("123 456", "123456")]
    [InlineData("12345", null)]
    [InlineData("12345a", null)]
    [InlineData(null, null)]
    public void Only_six_digits_are_a_code(string? typed, string? expected) => Assert.Equal(expected, Totp.Normalize(typed));

    [Fact]
    public void The_setup_address_names_the_issuer_and_account()
    {
        var uri = Totp.Uri("fuseraft", "alice", RfcSecret);
        Assert.StartsWith("otpauth://totp/fuseraft:alice?secret=" + RfcSecret, uri);
        Assert.Contains("issuer=fuseraft", uri);
        Assert.Equal("GEZD GNBV", Totp.Grouped(RfcSecret)[..9]);
    }
}
