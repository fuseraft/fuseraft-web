using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class InvitesCommandTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fw-invites-cmd-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void Add_PrintsTheCodeOnce_ListShowsIt_AndRevokeRemovesIt()
    {
        var store  = new InviteStore(Path.Combine(_dir, "invites.json"), new ServerAudit(Path.Combine(_dir, "audit.jsonl")));
        var output = new StringWriter();

        Assert.Equal(0, InvitesCommand.Execute(store, ["add", "--uses", "3", "--days", "2", "--note", "class"], output));
        var code = output.ToString().Split('\n')[0].Trim();
        Assert.True(store.IsValid(code));
        var invite = Assert.Single(store.All);
        Assert.Equal((3, "class"), (invite.MaxUses, invite.Note));

        output = new StringWriter();
        InvitesCommand.Execute(store, ["list"], output);
        Assert.Contains("0/3 used", output.ToString());
        Assert.DoesNotContain(code, output.ToString());

        InvitesCommand.Execute(store, ["revoke", invite.Id], new StringWriter());
        Assert.Empty(store.All);
    }

    [Fact]
    public void BadArguments_AreRefused()
    {
        var store = new InviteStore(Path.Combine(_dir, "invites.json"), new ServerAudit(Path.Combine(_dir, "audit.jsonl")));
        Assert.Throws<ArgumentException>(() => InvitesCommand.Execute(store, ["add", "--days", "zero"], new StringWriter()));
        Assert.Equal(1, InvitesCommand.Execute(store, ["frobnicate"], new StringWriter()));
    }
}
