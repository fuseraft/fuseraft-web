using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class WorkspaceAccessTests
{
    private static WebUser User(bool admin, params string[] roots) => new()
    {
        Id = "u1", UserName = "u", Home = "/h", IsAdmin = admin, WorkspaceRoots = [.. roots],
    };

    [Theory]
    [InlineData("/srv/bob", true)]
    [InlineData("/srv/bob/project/o.yaml", true)]
    [InlineData("/srv/bob/../alice", false)]
    [InlineData("/srv/bobby", false)]
    [InlineData("/etc/passwd", false)]
    public void NonAdmin_StaysUnderTheirRoots(string path, bool allowed)
    {
        Assert.Equal(allowed, WorkspaceAccess.For(User(false, "/srv/bob")).Allows(path));
    }

    [Fact]
    public void Admin_GoesAnywhere()
    {
        Assert.True(WorkspaceAccess.For(User(true, "/srv/bob")).Allows("/etc"));
    }

    [Fact]
    public void Check_ResolvesRelativeToTheBase()
    {
        var access = WorkspaceAccess.For(User(false, "/srv/bob"));

        Assert.Equal(Path.GetFullPath("/srv/bob/w/o.yaml"), access.Check("o.yaml", "/srv/bob/w"));
        Assert.Throws<UnauthorizedAccessException>(() => access.Check("../../../etc/x", "/srv/bob/w"));
    }

    [Fact]
    public void Picker_CantStepAboveARoot()
    {
        var access = WorkspaceAccess.For(User(false, "/srv/bob"));

        Assert.False(access.CanLeave("/srv/bob"));
        Assert.True(access.CanLeave("/srv/bob/project"));
    }

    [Fact]
    public void ALinkInsideARoot_IsJudgedByWhereItLeads()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("fw-access-");
        try
        {
            var root    = Directory.CreateDirectory(Path.Combine(dir.FullName, "bob")).FullName;
            var outside = Directory.CreateDirectory(Path.Combine(dir.FullName, "alice")).FullName;
            Directory.CreateSymbolicLink(Path.Combine(root, "escape"), outside);
            Directory.CreateDirectory(Path.Combine(root, "real"));
            Directory.CreateSymbolicLink(Path.Combine(root, "inside"), Path.Combine(root, "real"));
            var access = WorkspaceAccess.For(User(false, root));

            Assert.False(access.Allows(Path.Combine(root, "escape")));
            Assert.False(access.Allows(Path.Combine(root, "escape", "team.yaml")));
            Assert.True(access.Allows(Path.Combine(root, "inside", "team.yaml")));
            Assert.True(access.Allows(Path.Combine(root, "new", "team.yaml")));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void ARootThatIsALink_StillHoldsItsOwnFiles()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("fw-access-");
        try
        {
            var real = Directory.CreateDirectory(Path.Combine(dir.FullName, "disk", "bob")).FullName;
            var link = Path.Combine(dir.FullName, "bob");
            Directory.CreateSymbolicLink(link, real);

            Assert.True(WorkspaceAccess.For(User(false, link)).Allows(Path.Combine(link, "team.yaml")));
        }
        finally { dir.Delete(recursive: true); }
    }
}
