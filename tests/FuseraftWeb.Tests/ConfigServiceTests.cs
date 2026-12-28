using fuseraft.Web.Models;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Cli;
using fuseraft.Web.Services.Users;
using Microsoft.Extensions.Options;

namespace FuseraftWeb.Tests;

public sealed class ConfigServiceTests
{
    [Theory]
    [InlineData("statemachine", "steps")]
    [InlineData("magentic", "magentic")] // CLI 1.43.0 and older
    [InlineData(null, null)]
    public void Flow_UsesTeamFileWords(string? selectionType, string? flow) =>
        Assert.Equal(flow, new WireConfigSummary { SelectionType = selectionType }.Flow);

    [Fact]
    public async Task Validate_SeesTheKeysASessionGets()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("fuseraft-validate-").FullName;
        try
        {
            var script = Path.Combine(dir, "fuseraft");
            File.WriteAllText(script, """
                #!/bin/sh
                printf '{"protocolVersion":1,"item":{"path":"%s","valid":true,"issues":[{"level":"warning","message":"%s"}]}}\n' "$2" "${ANTHROPIC_API_KEY:-none}"
                """.Replace("\r\n", "\n"));
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var cli = new FuseraftCli(Options.Create(new FuseraftCliOptions { Binary = script }));
            var profiles = new ModelProfileService(Path.Combine(dir, "home"), "test", useKeychain: false);
            await profiles.SaveAsync(new ModelProfile { Id = "a1", Name = "Claude", Provider = "anthropic" }, "sk-test", AuditActor.System);

            var result = await new ConfigService(cli, WorkspaceAccess.Unrestricted, profiles).ValidateAsync(Path.Combine(dir, "team.yaml"));

            Assert.Equal("sk-test", Assert.Single(result.Issues).Message);
        }
        finally { Directory.Delete(dir, true); }
    }
}
