using Microsoft.Extensions.Options;
using fuseraft.Web.Services;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Themes;
using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public sealed class ThemeStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fuseraft-web-themes").FullName;
    private static readonly AuditActor Actor = new("u1", "admin", "web");
    private static readonly WebUser Admin = new() { Id = "a", UserName = "admin", IsAdmin = true, Home = "/h/a" };
    private static readonly WebUser Maker = new() { Id = "m", UserName = "maker", CanMakeThemes = true, Home = "/h/m" };
    private static readonly WebUser Plain = new() { Id = "p", UserName = "plain", Home = "/h/p" };

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private ThemeStore Store() => new(Options.Create(new WebOptions { DataDirectory = _dir }), new ServerAudit(Path.Combine(_dir, "audit.jsonl")));

    private static Dictionary<string, string> With(string token, string color) => new() { [token] = color };
    private static readonly Dictionary<string, string> Empty = [];

    [Fact]
    public void OnlyAdmins_AndAccountsAllowed_MakeThemes()
    {
        var s = Store();

        Assert.NotNull(s.Create(Admin, "A", ColorSchemes.Light, With("accent", "#123456"), Actor));
        Assert.NotNull(s.Create(Maker, "M", ColorSchemes.Dark, With("accent", "#123456"), Actor));
        Assert.Contains("can't make themes", Assert.Throws<ThemeException>(() => s.Create(Plain, "P", ColorSchemes.Light, Empty, Actor)).Message);
    }

    [Fact]
    public void APrivateTheme_IsSeenOnlyByItsMaker_UntilShared()
    {
        var s = Store();
        var t = s.Create(Maker, "Mine", ColorSchemes.Dark, Empty, Actor);

        Assert.DoesNotContain(s.VisibleTo(Plain), x => x.Id == t.Id);
        Plain.ThemeId = t.Id;
        Assert.Null(s.For(Plain));

        s.SetShared(Maker, t.Id, true, Actor);

        Assert.Contains(s.VisibleTo(Plain), x => x.Id == t.Id);
        Assert.Equal(t.Id, s.For(Plain)?.Id);
        Assert.False(ThemeStore.CanEdit(Plain, t));
        Assert.Throws<ThemeException>(() => s.Delete(Plain, t.Id, Actor));
        Plain.ThemeId = null;
    }

    [Fact]
    public void TheDefault_AppliesToAccountsThatHaventPicked_AndToSignInPages()
    {
        var s = Store();
        var t = s.Create(Admin, "House", ColorSchemes.Light, Empty, Actor);
        Assert.Contains("Share the theme", Assert.Throws<ThemeException>(() => s.SetDefault(Admin, t.Id, Actor)).Message);
        s.SetShared(Admin, t.Id, true, Actor);
        Assert.Throws<ThemeException>(() => s.SetDefault(Maker, t.Id, Actor));

        s.SetDefault(Admin, t.Id, Actor);

        var picker = new WebUser { Id = "x", UserName = "x", Home = "/h/x", ThemeId = ThemeStore.BuiltIn };
        Assert.Equal(t.Id, s.For(new WebUser { Id = "y", UserName = "y", Home = "/h/y" })?.Id);
        Assert.Equal(t.Id, s.For(null)?.Id);
        Assert.Null(s.For(picker));

        s.SetShared(Admin, t.Id, false, Actor);
        Assert.Null(s.Default);
    }

    [Fact]
    public void Themes_SurviveARestart_AndDeletingResetsTheDefault()
    {
        var s = Store();
        var t = s.Create(Admin, "Kept", ColorSchemes.Dark, With("text", "#eeeeee"), Actor);
        s.SetShared(Admin, t.Id, true, Actor);
        s.SetDefault(Admin, t.Id, Actor);

        var again = Store();
        Assert.Equal("#eeeeee", again.Find(t.Id)!.Colors["text"]);
        Assert.Equal(t.Id, again.Default?.Id);

        again.Delete(Admin, t.Id, Actor);
        Assert.Null(Store().Default);
    }

    [Theory]
    [InlineData("red")]
    [InlineData("#12345")]
    [InlineData("#123456; } body { display: none")]
    [InlineData("url(https://evil.example/x)")]
    public void OnlyHexColours_ReachAStylesheet(string value)
    {
        Assert.Contains("not a colour", Assert.Throws<ThemeException>(() => Store().Create(Admin, "X", ColorSchemes.Light, With("bg", value), Actor)).Message);
    }

    [Fact]
    public void OnlyKnownTokens_CanBeSet()
    {
        Assert.Contains("isn't a colour a theme can set", Assert.Throws<ThemeException>(() =>
            Store().Create(Admin, "X", ColorSchemes.Light, With("font-family", "#000000"), Actor)).Message);
    }

    [Fact]
    public void Css_SetsEveryToken_FromTheBaseWhereUnset()
    {
        var css = Themes.Css(new Theme { Id = "t", Name = "T", Base = ColorSchemes.Dark, Colors = With("accent", "#ABC") });

        Assert.Contains("--accent: #aabbcc;", css);
        Assert.Contains("--bg: #0a0a0a;", css);
        Assert.Contains("color-scheme: dark;", css);
        Assert.Equal(Themes.Tokens.Count, css.Split("\n").Count(l => l.TrimStart().StartsWith("--") && !l.Contains("backdrop") && !l.Contains("shadow")));
    }

    [Fact]
    public void Contrast_FollowsWcag()
    {
        Assert.Equal(21, Themes.Contrast("#000000", "#ffffff"), 1);
        Assert.Equal(1, Themes.Contrast("#777777", "#777777"), 3);
        Assert.Empty(Themes.Check(Themes.Light, ColorSchemes.Light));
        Assert.Empty(Themes.Check(Themes.Dark, ColorSchemes.Dark));

        var warnings = Themes.Check(With("text", "#eeeeee"), ColorSchemes.Light);

        Assert.Contains(warnings, w => w.Foreground == "text" && w.Background == "bg" && w.Needed == 4.5);
    }

    [Fact]
    public void AnExportedTheme_ReadsBack()
    {
        var t = new Theme { Id = "t", Name = "Sunset", Base = ColorSchemes.Dark, Colors = With("accent", "#ff8800"), Author = "maker", OwnerId = "m" };

        var json = Themes.Export(t);
        var (name, scheme, colors) = Themes.Read(json);

        Assert.DoesNotContain("\"m\"", json);
        Assert.Equal(("Sunset", ColorSchemes.Dark, "#ff8800"), (name, scheme, colors["accent"]));
    }

    [Theory]
    [InlineData("{\"format\":\"other\",\"version\":1,\"name\":\"x\",\"base\":\"light\",\"colors\":{}}", "isn't a fuseraft Command theme")]
    [InlineData("{\"format\":\"fuseraft-command-theme\",\"version\":2,\"name\":\"x\",\"base\":\"light\",\"colors\":{}}", "newer")]
    [InlineData("{\"format\":\"fuseraft-command-theme\",\"version\":1,\"name\":\"x\",\"base\":\"sepia\",\"colors\":{}}", "light or dark")]
    [InlineData("not json", "isn't a theme file")]
    public void BadThemeFiles_SayWhy(string json, string why)
    {
        Assert.Contains(why, Assert.Throws<ThemeException>(() => Themes.Read(json)).Message);
    }
}
