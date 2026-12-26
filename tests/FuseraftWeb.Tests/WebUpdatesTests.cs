using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services;

namespace FuseraftWeb.Tests;

public class WebUpdatesTests
{
    private sealed class Fake(Func<string> answer, bool check = true)
        : WebUpdates(Options.Create(new WebUpdateOptions { Check = check }), NullLogger<WebUpdates>.Instance)
    {
        public int Calls;
        protected override Task<string> FetchAsync(CancellationToken ct) { Calls++; return Task.FromResult(answer()); }
    }

    private static string Releases(params string[] tags) =>
        "[" + string.Join(",", tags.Select(t =>
            $$"""{"tag_name":"{{t.TrimEnd('-', 'p', 'd')}}","draft":{{(t.EndsWith("-d") ? "true" : "false")}},"prerelease":{{(t.EndsWith("-p") ? "true" : "false")}},"html_url":"https://example.test/{{t}}","assets":[]}""")) + "]";

    [Fact]
    public async Task FindsTheNewestPublishedRelease()
    {
        var u = new Fake(() => Releases("v9998.0.0-p", "v9997.0.0-d", "v9990.1.0", "v0.1.0"));

        var s = await u.CheckAsync();

        Assert.Equal(new Version(9990, 1, 0), s!.Latest);
        Assert.Equal("https://example.test/v9990.1.0", s.NotesUrl);
        Assert.Null(s.Error);
    }

    [Fact]
    public void Newer_ComparesWithThisServer()
    {
        Assert.True(new WebUpdateStatus(new Version(9999, 0, 0), null, DateTimeOffset.UtcNow, null).Newer
                    || WebUpdates.Current is null);
        Assert.False(new WebUpdateStatus(new Version(0, 0, 1), null, DateTimeOffset.UtcNow, null).Newer);
        Assert.False(new WebUpdateStatus(null, null, DateTimeOffset.UtcNow, "offline").Newer);
    }

    [Fact]
    public async Task ARecentCheck_IsReused_UnlessForced()
    {
        var u = new Fake(() => Releases("v1.0.0"));

        await u.CheckAsync();
        await u.CheckAsync();
        Assert.Equal(1, u.Calls);

        await u.CheckAsync(force: true);
        Assert.Equal(2, u.Calls);
    }

    [Fact]
    public async Task AFailedCheck_SaysWhy_AndKeepsWhatItKnew()
    {
        var fail = false;
        var u = new Fake(() => fail ? throw new HttpRequestException("no route to host") : Releases("v2.0.0"));
        await u.CheckAsync();

        fail = true;
        var s = await u.CheckAsync(force: true);

        Assert.Contains("no route to host", s!.Error);
        Assert.Equal(new Version(2, 0, 0), s.Latest);
    }

    [Fact]
    public async Task Off_NeverCalls()
    {
        var u = new Fake(() => Releases("v1.0.0"), check: false);

        Assert.Null(await u.CheckAsync(force: true));
        Assert.Equal(0, u.Calls);
    }

    [Fact]
    public async Task Changed_FiresOnlyWhenTheAnswerChanges()
    {
        var tag = "v1.0.0";
        var u = new Fake(() => Releases(tag));
        var fired = 0;
        u.Changed += () => fired++;

        await u.CheckAsync(force: true);
        await u.CheckAsync(force: true);
        tag = "v1.1.0";
        await u.CheckAsync(force: true);

        Assert.Equal(2, fired);
    }
}
