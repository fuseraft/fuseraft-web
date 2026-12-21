using fuseraft.Web.Components.Pages;

namespace FuseraftWeb.Tests;

public sealed class DefaultsTests
{
    [Theory]
    [InlineData("repl.maxTurnInputTokens", "Max turn input tokens")]
    [InlineData("mcp.wiki.toolTimeoutSeconds", "wiki: tool timeout seconds")]
    [InlineData("mcp.docs.v2.enabled", "docs.v2: enabled")]
    [InlineData("instructions.fileNames", "File names")]
    public void Label_NamesAnMcpServersSettingByServer(string key, string label) =>
        Assert.Equal(label, Defaults.Label(key));
}
