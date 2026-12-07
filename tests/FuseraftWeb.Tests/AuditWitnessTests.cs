using fuseraft.Web.Models;
using fuseraft.Web.Services;

namespace FuseraftWeb.Tests;

public sealed class AuditWitnessTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fuseraft-witness-" + Guid.NewGuid().ToString("N")[..8]);

    public AuditWitnessTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void It_keeps_the_last_intact_head_across_restarts_and_ignores_a_broken_check()
    {
        var path = Path.Combine(_dir, "audit-heads.json");
        var key  = AuditWitness.Remote(Guid.NewGuid(), "medic");
        var witness = new AuditWitness(path);
        Assert.Null(witness.Head(key));

        witness.Saw(key, new WireBotAuditCheck { Intact = true, Head = "h1" });
        witness.Saw(key, new WireBotAuditCheck { Intact = false, Head = "h0", Problem = "edited" });
        witness.Saw(AuditWitness.Local(_dir, "medic"), new WireBotAuditCheck { Intact = true, Head = "other" });

        Assert.Equal("h1", new AuditWitness(path).Head(key));
        Assert.Equal("other", new AuditWitness(path).Head(AuditWitness.Local(_dir, "medic")));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }

    [Fact]
    public void A_forgotten_head_is_gone_and_the_next_one_is_kept()
    {
        var path = Path.Combine(_dir, "audit-heads.json");
        var key  = AuditWitness.Local(_dir, "medic");
        var witness = new AuditWitness(path);
        witness.Saw(key, new WireBotAuditCheck { Intact = true, Head = "old" });

        witness.Forget(key);
        Assert.Null(new AuditWitness(path).Head(key));
        witness.Saw(key, new WireBotAuditCheck { Intact = true, Head = "new" });

        Assert.Equal("new", new AuditWitness(path).Head(key));
    }
}
