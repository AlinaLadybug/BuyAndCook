using System.Globalization;
using BuyAndCook.Application.Services;
using BuyAndCook.Domain.Models;

namespace BuyAndCook.Web.Services;

/// <summary>How amounts, times, counts and source sites are written.</summary>
public static class RecipeText
{
    private static readonly CultureInfo Ukrainian = CultureInfo.GetCultureInfo("uk-UA");

    // 0 means the amount is unknown: show only the unit.
    public static string Amount(Ingredient ingredient)
    {
        if (ingredient.Quantity <= 0)
        {
            return ingredient.Unit;
        }

        var (mark, shown) = ServingsScale.Show((decimal)ingredient.Quantity);
        return $"{mark}{shown.ToString("#,0.##", Ukrainian)} {ingredient.Unit}".Trim();
    }

    internal static string Duration(int minutes) => (minutes / 60, minutes % 60) switch
    {
        (0, var rest) => $"{rest} хв",
        (var hours, 0) => $"{hours} год",
        var (hours, rest) => $"{hours} год {rest} хв"
    };

    internal static string Plural(int count, string one, string few, string many)
    {
        var word = (count % 10, count % 100) switch
        {
            (1, not 11) => one,
            (>= 2 and <= 4, < 12 or > 14) => few,
            _ => many
        };
        return $"{count} {word}";
    }

    internal static bool IsWebUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    // IdnHost: a look-alike international host shows as punycode, not as Cookpad.
    public static string SourceName(string url)
    {
        string host;
        try
        {
            host = new Uri(url).IdnHost;
        }
        catch (UriFormatException)
        {
            // Some hosts parse as a web address but have no punycode form.
            return "сайті-джерелі";
        }
        if (host == "cookpad.com" || host.EndsWith(".cookpad.com", StringComparison.Ordinal))
        {
            return "Cookpad";
        }
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }
}
