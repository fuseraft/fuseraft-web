using fuseraft.Web.Models;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class ConfigServiceTests
{
    [Theory]
    [InlineData("statemachine", "steps")]
    [InlineData("magentic", "magentic")]
    [InlineData(null, null)]
    public void Flow_UsesTeamFileWords(string? selectionType, string? flow) =>
        Assert.Equal(flow, new WireConfigSummary { SelectionType = selectionType }.Flow);
}
