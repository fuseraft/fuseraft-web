using fuseraft.Web.Services.Cli;

namespace FuseraftWeb.Tests;

public class GitHubCliReleasesTests
{
    [Fact]
    public void Parse_KeepsPublishedReleases_NewestFirst_WithHttpsAssets()
    {
        var json = """
            [
              {"tag_name":"v1.55.2","draft":false,"prerelease":false,"published_at":"2026-12-25T22:00:00Z","html_url":"https://github.com/fuseraft/fuseraft-cli/releases/tag/v1.55.2",
               "assets":[{"name":"SHA256SUMS","browser_download_url":"https://github.com/x/SHA256SUMS"},
                         {"name":"evil","browser_download_url":"http://github.com/x/evil"}]},
              {"tag_name":"v1.56.0","draft":false,"prerelease":false,"assets":[]},
              {"tag_name":"v1.57.0-rc.1","draft":false,"prerelease":true,"assets":[]},
              {"tag_name":"v1.58.0","draft":true,"prerelease":false,"assets":[]},
              {"tag_name":"nightly","draft":false,"prerelease":false,"assets":[]},
              {"tag_name":"v1.54","draft":false,"prerelease":false,"assets":[]}
            ]
            """;

        var releases = GitHubCliReleases.Parse(json);

        Assert.Equal(["1.56.0", "1.55.2"], releases.Select(r => r.Version.ToString()));
        var r = releases[1];
        Assert.Equal(["SHA256SUMS"], r.Assets.Keys);
        Assert.Equal("v1.55.2", r.Tag);
        Assert.Equal("https://github.com/fuseraft/fuseraft-cli/releases/tag/v1.55.2", r.NotesUrl);
    }

    [Theory]
    [InlineData("linux-x64", "fuseraft-1.55.2-linux-x64.tar.gz")]
    [InlineData("osx-arm64", "fuseraft-1.55.2-osx-arm64.tar.gz")]
    [InlineData("win-x64", "fuseraft-1.55.2-win-x64.zip")]
    public void ArchiveName_MatchesTheReleaseFiles(string rid, string expected)
    {
        Assert.Equal(expected, CliRelease.ArchiveName(new Version(1, 55, 2), rid));
    }

    [Fact]
    public void CurrentRid_IsOneFuseraftPublishes()
    {
        Assert.Contains(GitHubCliReleases.CurrentRid(), new[] { "linux-x64", "linux-arm64", "osx-x64", "osx-arm64", "win-x64", null });
    }
}
