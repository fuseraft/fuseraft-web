using fuseraft.Web.Services;

namespace FuseraftWeb.Tests;

public sealed class CostFormatTests
{
    [Theory]
    [InlineData("0", "$0.00")]
    [InlineData("0.0042", "$0.0042")]
    [InlineData("0.058", "$0.058")]
    [InlineData("0.1234", "$0.123")]
    [InlineData("12.4", "$12.40")]
    [InlineData("1234.5", "$1,234.50")]
    public void Dollars_GivesSmallAmountsMoreDigits(string dollars, string expected) =>
        Assert.Equal(expected, CostFormat.Dollars(decimal.Parse(dollars, System.Globalization.CultureInfo.InvariantCulture)));
}
