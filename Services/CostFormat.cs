using System.Globalization;

namespace fuseraft.Web.Services;

/// <summary>Dollar amounts the way the CLI writes them: more digits for small ones, so a cheap turn doesn't read as free.</summary>
public static class CostFormat
{
    public static string Dollars(decimal dollars) => dollars switch
    {
        0 => "$0.00",
        < 0.01m => "$" + dollars.ToString("0.0000", CultureInfo.InvariantCulture),
        < 1m => "$" + dollars.ToString("0.000", CultureInfo.InvariantCulture),
        _ => "$" + dollars.ToString("#,0.00", CultureInfo.InvariantCulture),
    };
}
