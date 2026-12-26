using System.Security.Cryptography;
using fuseraft.Web.Services.Backups;

namespace FuseraftWeb.Tests;

public class BackupCryptoTests
{
    static BackupCryptoTests() => BackupCrypto.Iterations = 1_000;

    private const string Pass = "correct horse battery";

    private static byte[] Seal(byte[] plain, string pass = Pass)
    {
        using var ms = new MemoryStream();
        using (var s = BackupCrypto.Encrypt(ms, pass, "0.24.0")) s.Write(plain);
        return ms.ToArray();
    }

    private static byte[] Open(byte[] sealedBytes, string pass = Pass)
    {
        using var s = BackupCrypto.Decrypt(new MemoryStream(sealedBytes), pass);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1024 * 1024)]          // exactly one chunk
    [InlineData(1024 * 1024 + 1)]
    [InlineData(3 * 1024 * 1024 + 17)]
    public void RoundTrips(int size)
    {
        var plain = RandomNumberGenerator.GetBytes(size);

        Assert.Equal(plain, Open(Seal(plain)));
    }

    [Fact]
    public void TheContents_AreNotInTheFile()
    {
        var plain = System.Text.Encoding.UTF8.GetBytes(new string('x', 5000) + "ghp_SECRET_TOKEN");

        Assert.DoesNotContain("ghp_SECRET_TOKEN", System.Text.Encoding.Latin1.GetString(Seal(plain)));
    }

    [Fact]
    public void AWrongPassphrase_SaysSo()
    {
        var file = Seal(RandomNumberGenerator.GetBytes(100));

        Assert.Contains("Wrong passphrase", Assert.Throws<BackupException>(() => Open(file, "another passphrase")).Message);
    }

    [Fact]
    public void AFileCutAtAChunkBoundary_IsRefused()
    {
        var file = Seal(RandomNumberGenerator.GetBytes(2 * 1024 * 1024 + 10));
        var headerEnd = file.Length - (2 * 1024 * 1024 + 10) - 3 * (4 + 16);
        var firstChunkOnly = file[..(headerEnd + 4 + 1024 * 1024 + 16)];

        Assert.Contains("cut short", Assert.Throws<BackupException>(() => Open(firstChunkOnly)).Message);
    }

    [Fact]
    public void AFlippedByte_IsRefused()
    {
        var file = Seal(RandomNumberGenerator.GetBytes(3000));
        file[^20] ^= 1;

        Assert.Throws<BackupException>(() => Open(file));
    }

    [Fact]
    public void AChangedHeader_IsRefused()
    {
        var file = Seal(RandomNumberGenerator.GetBytes(3000));
        var text = System.Text.Encoding.Latin1.GetString(file);
        var at = text.IndexOf("0.24.0", StringComparison.Ordinal);
        file[at] = (byte)'9';

        Assert.Throws<BackupException>(() => Open(file));
    }

    [Fact]
    public void DataAfterTheEnd_IsRefused()
    {
        var file = Seal(RandomNumberGenerator.GetBytes(10));

        Assert.Contains("after its end", Assert.Throws<BackupException>(() => Open([.. file, 0, 0, 0, 0])).Message);
    }

    [Fact]
    public void ReadHeader_NeedsNoPassphrase()
    {
        var (header, _) = BackupCrypto.ReadHeader(new MemoryStream(Seal([1, 2, 3])));

        Assert.Equal("fuseraft Command", header.Product);
        Assert.Equal("0.24.0", header.WebVersion);
    }

    [Fact]
    public void SomethingElse_IsntABackup()
    {
        Assert.Contains("isn't a fuseraft Command backup", Assert.Throws<BackupException>(() => BackupCrypto.ReadHeader(new MemoryStream("PK\u0003\u0004 nope"u8.ToArray()))).Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("short")]
    public void WeakPassphrases_AreRefused(string? pass) => Assert.NotNull(BackupCrypto.PassphraseProblem(pass));
}
