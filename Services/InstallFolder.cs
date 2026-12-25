namespace fuseraft.Web.Services;

/// <summary>Where the server finds its <c>wwwroot</c> and <c>appsettings.json</c>.</summary>
public static class InstallFolder
{
    /// <summary>
    /// The install folder when the working directory isn't it, as under a service with another WorkingDirectory: ASP.NET
    /// takes its content root from the working directory, and then serves every stylesheet and script empty. Null keeps
    /// ASP.NET's choice, as does a content root set with --contentRoot or ASPNETCORE_CONTENTROOT.
    /// </summary>
    public static string? ContentRoot(string[] args, string workingDirectory, string installDirectory,
        Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        if (args.Any(a => a.StartsWith("--contentRoot", StringComparison.OrdinalIgnoreCase))
            || !string.IsNullOrEmpty(environment("ASPNETCORE_CONTENTROOT")) || !string.IsNullOrEmpty(environment("DOTNET_CONTENTROOT")))
            return null;
        if (Directory.Exists(Path.Combine(workingDirectory, "wwwroot"))) return null;
        return Directory.Exists(Path.Combine(installDirectory, "wwwroot")) ? installDirectory : null;
    }
}
