using fuseraft.Web.Models;
using fuseraft.Web.Services;

namespace FuseraftWeb.Tests;

public sealed class CliModelImportTests
{
    private readonly FakeCli _cli = new();

    private static string Settings(string type, string model, string endpoint, string keyVar) => $$"""
        {"protocolVersion":1,"items":[
          {"key":"provider.modelId","kind":"text","value":"{{model}}"},
          {"key":"provider.endpoint","kind":"text","value":"{{endpoint}}"},
          {"key":"provider.type","kind":"text","value":"{{type}}"},
          {"key":"provider.apiKeyEnvVar","kind":"text","value":"{{keyVar}}"},
          {"key":"repl.theme","kind":"text","value":"dark"}]}
        """;

    [Fact]
    public async Task Read_TurnsFuseraftsProviderSettingsIntoAConnection()
    {
        _cli.Responses["settings show --json"] = Settings("OpenAI", "grok-4.7", "https://api.x.ai/v1", "XAI_API_KEY");

        var model = await new CliModelImport(_cli).ReadAsync();

        Assert.Equal(new CliModel("openai", "grok-4.7", "https://api.x.ai/v1", "XAI_API_KEY"), model);
    }

    [Fact]
    public async Task Read_WithNoModelSet_IsNull()
    {
        _cli.Responses["settings show --json"] = Settings("", "", "", "");

        Assert.Null(await new CliModelImport(_cli).ReadAsync());
    }

    [Fact]
    public async Task Key_PrefersFuseraftsKeychain()
    {
        _cli.StoredKey = "sk-keychain";
        var model = new CliModel("openai", "grok-4.7", "https://api.x.ai/v1", "XAI_API_KEY");

        Assert.Equal("sk-keychain", await new CliModelImport(_cli).KeyAsync(model, _ => "sk-env"));
    }

    [Fact]
    public async Task Key_FallsBackToTheVariableFuseraftsSettingsName()
    {
        var model = new CliModel("openai", "grok-4.7", "https://api.x.ai/v1", "XAI_API_KEY");

        Assert.Equal("sk-env", await new CliModelImport(_cli).KeyAsync(model, n => n == "XAI_API_KEY" ? "sk-env" : null));
        Assert.Null(await new CliModelImport(_cli).KeyAsync(model, _ => null));
        Assert.Null(await new CliModelImport(_cli).KeyAsync(model with { KeyEnvVar = null }, _ => "sk-env"));
    }

    [Fact]
    public void SameAs_MatchesAProfileOnTheSameModelAndEndpoint()
    {
        var model = new CliModel("openai", "grok-4.7", "https://api.x.ai/v1", null);

        Assert.True(model.SameAs(new ModelProfile { ModelId = "grok-4.7", Endpoint = "https://api.x.ai/v1/" }));
        Assert.False(model.SameAs(new ModelProfile { ModelId = "grok-4.7", Endpoint = "" }));
        Assert.False(model.SameAs(new ModelProfile { ModelId = "grok-4", Endpoint = "https://api.x.ai/v1" }));
    }
}
