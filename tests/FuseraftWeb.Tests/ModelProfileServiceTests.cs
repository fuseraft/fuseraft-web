using fuseraft.Web.Models;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Audit;

namespace FuseraftWeb.Tests;

public sealed class ModelProfileServiceTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("fuseraft-profiles-").FullName;

    public void Dispose() { try { Directory.Delete(_home, true); } catch { } }

    private async Task<Dictionary<string, string>> KeysFor(params (ModelProfile Profile, string Key)[] profiles)
    {
        var service = new ModelProfileService(_home, "test", useKeychain: false);
        foreach (var (profile, key) in profiles) await service.SaveAsync(profile, key, AuditActor.System);
        return await service.KeyEnvironmentAsync();
    }

    [Fact]
    public async Task AProfileForAProvidersOwnApi_AlsoLendsItsKeyTheProvidersUsualName()
    {
        var env = await KeysFor(
            (new ModelProfile { Id = "a1", Name = "Claude", Provider = "anthropic" }, "sk-ant-1"),
            (new ModelProfile { Id = "x1", Name = "Grok", Provider = "xai", Endpoint = "https://api.x.ai/v1" }, "xai-1"));

        Assert.Equal("sk-ant-1", env["FUSERAFT_PROFILE_a1_KEY"]);
        Assert.Equal("sk-ant-1", env["ANTHROPIC_API_KEY"]);
        Assert.Equal("xai-1", env["XAI_API_KEY"]);
    }

    [Fact]
    public async Task AKeyForAGatewayOrAnotherServer_NeverGetsTheVendorsName()
    {
        var env = await KeysFor(
            (new ModelProfile { Id = "g1", Name = "Gateway", Provider = "anthropic", Endpoint = "https://llm.example.com/v1" }, "gw-key"),
            (new ModelProfile { Id = "o1", Name = "Local", Provider = "openai", Endpoint = "http://api.openai.com/v1" }, "plain-http"),
            (new ModelProfile { Id = "z1", Name = "Other", Provider = "other" }, "other-key"));

        Assert.Equal("gw-key", env["FUSERAFT_PROFILE_g1_KEY"]);
        Assert.False(env.ContainsKey("ANTHROPIC_API_KEY"));
        Assert.False(env.ContainsKey("OPENAI_API_KEY"));
    }

    [Fact]
    public async Task TheFirstProfileForAProvider_KeepsItsUsualName()
    {
        var env = await KeysFor(
            (new ModelProfile { Id = "a1", Name = "Claude", Provider = "anthropic" }, "first"),
            (new ModelProfile { Id = "a2", Name = "Claude 2", Provider = "anthropic", Endpoint = "https://api.anthropic.com" }, "second"));

        Assert.Equal("first", env["ANTHROPIC_API_KEY"]);
        Assert.Equal("second", env["FUSERAFT_PROFILE_a2_KEY"]);
    }
}
