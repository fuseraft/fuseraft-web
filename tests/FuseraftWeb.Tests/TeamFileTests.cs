using fuseraft.Web.Services;

namespace FuseraftWeb.Tests;

public sealed class TeamFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"fuseraft_teamfile_{Guid.NewGuid():N}");

    public TeamFileTests() => Directory.CreateDirectory(Path.Combine(_dir, ".fuseraft", "config"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private void Make(string name) => File.WriteAllText(Path.Combine(_dir, ".fuseraft", "config", name), "team: {}");

    [Theory]
    [InlineData(new string[0], ".fuseraft/config/team.yaml")]
    [InlineData(new[] { "orchestration.yaml" }, ".fuseraft/config/orchestration.yaml")]
    [InlineData(new[] { "orchestration.json" }, ".fuseraft/config/orchestration.json")]
    [InlineData(new[] { "orchestration.json", "orchestration.yaml" }, ".fuseraft/config/orchestration.yaml")]
    [InlineData(new[] { "team.yaml", "orchestration.yaml" }, ".fuseraft/config/team.yaml")]
    public void In_PrefersTeamYaml_ThenAnEarlierOrchestrationFile(string[] files, string expected)
    {
        foreach (var f in files) Make(f);
        Assert.Equal(expected, TeamFile.In(_dir));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void In_NoWorkspace_IsTeamYaml(string? workspace) =>
        Assert.Equal(TeamFile.Default, TeamFile.In(workspace));
}
