using fuseraft.Web.Services.Users;

namespace FuseraftWeb.Tests;

public class ColorSchemesTests
{
    [Theory]
    [InlineData("light", "light")]
    [InlineData("dark", "dark")]
    [InlineData("system", "system")]
    [InlineData(null, "system")]
    [InlineData("", "system")]
    [InlineData("DARK", "system")]
    [InlineData("\"><script>", "system")]
    public void Normalize_KeepsOnlyKnownSchemes(string? value, string expected)
    {
        Assert.Equal(expected, ColorSchemes.Normalize(value));
    }

    [Theory]
    [InlineData("system", "light")]
    [InlineData("light", "dark")]
    [InlineData("dark", "system")]
    [InlineData("bogus", "light")]
    public void Next_StepsThroughAllThree(string current, string expected)
    {
        Assert.Equal(expected, ColorSchemes.Next(current));
    }
}
