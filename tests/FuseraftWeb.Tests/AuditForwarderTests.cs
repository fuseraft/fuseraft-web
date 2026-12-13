using Microsoft.Extensions.Logging.Abstractions;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class AuditForwarderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fw-audit-forward").FullName;
    private readonly ServerAudit _audit;
    private readonly StringWriter _out = new();

    public AuditForwarderTests() => _audit = new ServerAudit(Path.Combine(_dir, "audit.jsonl"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private AuditForwarder Forwarder(string? forward = "stdout") =>
        new(_audit, AuditConfig.Fixed(new AuditOptions { Forward = forward }), Path.Combine(_dir, "audit-forwarded"), _out, NullLogger<AuditForwarder>.Instance)
        {
            Poll = TimeSpan.FromHours(1),
        };

    private void Record(string who) => _audit.Record(AuditEvents.Auth, AuditEvents.SignIn, new AuditActor(null, who, "password"));

    private string[] Printed() => _out.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public async Task EachLine_IsPrintedAsWritten_SoTheCopyVerifies()
    {
        Record("before");
        var forwarder = Forwarder();
        await forwarder.StartAsync(default);

        Record("alice");
        Record("bob");
        await forwarder.StopAsync(default);

        var lines = File.ReadAllLines(_audit.Path);
        Assert.Equal(lines[1..], Printed());
        Assert.Contains("alice", Printed()[0]);
    }

    [Fact]
    public async Task LinesFromAnotherProcess_ArePickedUp()
    {
        var forwarder = Forwarder();
        await forwarder.StartAsync(default);

        var command = new ServerAudit(_audit.Path);
        command.Record(AuditEvents.User, AuditEvents.UserCreated, AuditActor.Shell, "carol");
        command.Record(AuditEvents.User, AuditEvents.UserCreated, AuditActor.Shell, "dave");
        Assert.Empty(Printed());
        forwarder.Pump();

        Assert.Equal(File.ReadAllLines(_audit.Path), Printed());
        Assert.Contains("carol", Printed()[0]);
        await forwarder.StopAsync(default);
    }

    [Fact]
    public async Task LinesWrittenWhileStopped_ArePrintedOnStart_AndHistoryIsntReplayed()
    {
        Record("history");
        var first = Forwarder();
        await first.StartAsync(default);
        Assert.Empty(Printed());
        await first.StopAsync(default);

        Record("while stopped");
        var second = Forwarder();
        await second.StartAsync(default);

        Assert.Contains("while stopped", Assert.Single(Printed()));
        await second.StopAsync(default);
    }

    [Fact]
    public async Task ALogCutShort_IsntReprinted_AndNewLinesStillAre()
    {
        Record("a");
        Record("b");
        var forwarder = Forwarder();
        await forwarder.StartAsync(default);
        File.WriteAllLines(_audit.Path, File.ReadAllLines(_audit.Path)[..1]);

        forwarder.Pump();
        Assert.Empty(Printed());

        Record("c");
        Assert.Contains("\"c\"", Assert.Single(Printed()));
        await forwarder.StopAsync(default);
    }

    [Fact]
    public async Task WithoutForward_NothingIsPrinted()
    {
        var forwarder = Forwarder(forward: null);
        await forwarder.StartAsync(default);

        Record("alice");
        await forwarder.StopAsync(default);

        Assert.Empty(Printed());
    }
}
