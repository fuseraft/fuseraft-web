using fuseraft.Web.Services;

namespace FuseraftWeb.Tests;

public sealed class InstallFolderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fw-install").FullName;
    private string Install => Path.Combine(_dir, "app");
    private string Elsewhere => Path.Combine(_dir, "work");

    public InstallFolderTests()
    {
        Directory.CreateDirectory(Path.Combine(Install, "wwwroot"));
        Directory.CreateDirectory(Elsewhere);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string? NoEnv(string _) => null;

    [Fact]
    public void A_working_directory_without_wwwroot_uses_the_install_folder() =>
        Assert.Equal(Install, InstallFolder.ContentRoot([], Elsewhere, Install, NoEnv));

    [Fact]
    public void Running_from_the_install_folder_keeps_ASP_NETs_choice() =>
        Assert.Null(InstallFolder.ContentRoot([], Install, Install, NoEnv));

    [Fact]
    public void A_working_directory_with_its_own_wwwroot_keeps_ASP_NETs_choice()
    {
        Directory.CreateDirectory(Path.Combine(Elsewhere, "wwwroot"));
        Assert.Null(InstallFolder.ContentRoot([], Elsewhere, Install, NoEnv));
    }

    [Fact]
    public void An_explicit_content_root_wins()
    {
        Assert.Null(InstallFolder.ContentRoot(["--contentRoot", "/x"], Elsewhere, Install, NoEnv));
        Assert.Null(InstallFolder.ContentRoot([], Elsewhere, Install, n => n == "ASPNETCORE_CONTENTROOT" ? "/x" : null));
    }

    [Fact]
    public void An_install_folder_without_wwwroot_keeps_ASP_NETs_choice() =>
        Assert.Null(InstallFolder.ContentRoot([], Elsewhere, Elsewhere, NoEnv));
}
