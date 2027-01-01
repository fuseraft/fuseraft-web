namespace fuseraft.Web.Services;

/// <summary>
/// Where a workspace's team file lives when none is named: <c>.fuseraft/config/team.yaml</c>, or the
/// <c>orchestration.yaml</c> (or <c>.json</c>) that projects made before fuseraft 1.62.0 have. Mirrors fuseraft's own
/// rule (fuseraft-cli src/Cli/Team/DefaultTeamFile.cs), since web always passes the CLI a path.
/// </summary>
public static class TeamFile
{
    public const string Default = ".fuseraft/config/team.yaml";

    private static readonly string[] Earlier = [".fuseraft/config/orchestration.yaml", ".fuseraft/config/orchestration.json"];

    /// <summary>The workspace's team file, relative to it: team.yaml, else an earlier orchestration file that exists, else team.yaml.</summary>
    public static string In(string? workspace)
    {
        if (string.IsNullOrWhiteSpace(workspace) || File.Exists(Path.Combine(workspace, Default))) return Default;
        return Earlier.FirstOrDefault(rel => File.Exists(Path.Combine(workspace, rel))) ?? Default;
    }
}
