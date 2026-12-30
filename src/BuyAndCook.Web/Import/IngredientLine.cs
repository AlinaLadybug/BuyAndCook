using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BuyAndCook.Web.Import;

/// <summary>
/// One ingredient line as written, read into name, quantity and unit (docs/CONTRACT.md). No aliases,
/// no morphology, no cup conversion: "склянка" is passed through. A line that is not understood stays
/// whole as the name, with quantity 0 and Recognised=false.
/// </summary>
public sealed record IngredientLine(string Original, string Name, double Quantity, string Unit, bool Recognised)
{
    private const string ToTaste = "за смаком";
    private const int MaxParsedLength = 300;
    private const double MaxQuantity = 100_000;
    private const double MaxCount = 50;

    private static readonly (string Unit, string Forms)[] Units =
    {
        ("кг", "кг|кілограм(?:и|а|ів)?"),
        ("мг", "мг"),
        ("г", "грам(?:и|а|ів)?|гр|г"),
        ("мл", "мл|мілілітр(?:и|а|ів)?"),
        ("л", "літр(?:и|а|ів)?|л"),
        ("ч. л.", @"(?:ч\.?|чайн\p{L}+)\s?(?:ложечк\p{L}*|ложк\p{L}*|ложок)|ч\.?\s?л"),
        ("ст. л.", @"(?:ст\.?|столов\p{L}+)\s?(?:ложк\p{L}*|ложок)|ст\.?\s?л"),
        ("шт", "штук[аи]?|шт"),
        ("зубчик", "зубчик(?:и|а|ів)?|зубок|зубки|зуб"),
        ("щіпка", "щіпк[аиу]|щіпок|дрібк[аиу]|дрібок"),
        ("пучок", "пучок|пучки|пучків"),
        ("банка", "банк[аиу]|банок"),
        ("головка", "головк[аиу]|головок"),
        ("пакетик", "пакетик(?:и|а|ів)?"),
        ("склянка", "склянк[аиу]|склянок|скл"),
    };

    private static readonly string AnyUnit = string.Join("|", Units.Select((u, i) => $"(?<u{i}>{u.Forms})"));
    private const string Number = @"(?:[0-9]{1,3}\s+[0-9]/[0-9]{1,2}|[0-9]{1,3}/[0-9]{1,3}|[0-9]{1,3}\s?[½¼¾⅓⅔⅛]|[0-9]{1,6}(?:[.,][0-9]{1,3})?|[½¼¾⅓⅔⅛])";
    private const string Amount = $@"(?<a>{Number})(?:\s*[-–—]\s*(?<b>{Number}))?";
    private const string Phrase = "(?:за смаком|до смаку|по смаку|на смак|за бажанням|за потреби)";
    private const string Pinch = "(?:щіпка|щіпку|дрібка|дрібку)";

    // "2 ст. л. олії"
    private static readonly Regex AmountFirst = Make(
        $@"^{Amount}(?:\s*(?:{AnyUnit})(?![\p{{L}}\d])\.?\s*(?:[-–—:]\s*)?|\s+)(?<name>.+)$");

    // "Олія – 2 ст. л.", "Яйця: 3", "Борошно 200 г" (without a separator the unit is required)
    private static readonly Regex NameFirst = Make(
        $@"^(?<name>.+?)(?:(?:\s*[–—:]|\s+-)\s*{Amount}(?:\s*(?:{AnyUnit})\.?)?|\s+{Amount}\s*(?:{AnyUnit})\.?)$");

    private static readonly Regex TasteFirst = Make($@"^{Phrase}(?:\s*[-–—:,])?\s+(?<name>.+)$");
    private static readonly Regex TasteLast = Make($@"^(?<name>.+?)(?:\s*[-–—:,]\s*|\s+|\s*\(\s*){Phrase}\s*\)?$");
    private static readonly Regex PinchFirst = Make($@"^{Pinch}\s+(?<name>.+)$");
    private static readonly Regex PinchLast = Make($@"^(?<name>.+?)(?:\s*[–—:]|\s+-)\s*{Pinch}$");

    // Words that are a measure the contract has no unit for, or too vague to choose one.
    private static readonly Regex NotAName = Make(
        @"^(?:(?:ложк|ложок|ложечк|пачк|пачок|пачечк|упаковк|скибк|скибоч|скибок|шматк|шматоч|жмен|крапл|крапель|стакан)\p{L}*" +
        $@"|пучка|кіло|пів|ст|ч|дес|стак|х|x|{string.Join("|", Units.Select(u => u.Forms))})(?![\p{{L}}\d])");

    // Without a unit the amount would become "шт", so anything that looks like a measure of its own is
    // refused: Latin text, abbreviations, containers and every unit word.
    private static readonly Regex OtherMeasure = Make(
        @"^[^\p{L}]*[a-z]|^\p{L}{1,4}\.|(?<!\p{L})(?:(?:(?:ложк|ложок|ложеч|склянк|склянок|стакан|чаш|горнят|горщик" +
        "|пляшк|пляшок|пляшеч|відр|відер|качан|пачк|пачок|пачеч|упаковк|упаковок|пакет|слоїк|слоїч|бляшан|жерстян|коробк|коробок" +
        "|миск|мисок|тарілк|тарілок|келих|чарк|чарок|кухол|кухл|банк|банок|баноч|пучк|пучок|пучеч|жмен|жмін|шматк|шматоч|скибк" +
        "|скибоч|скибок|крапл|крапел|кубик|брикет|гілк|гілоч|гілок|стебл|стебел|кіло|грам|літр|порці|пів(?:ложк|склянк|чашк|літр|пачк|банк))\\p{L}*" +
        $@"|{string.Join("|", Units.Select(u => u.Forms))}|ст|ч|дес|стак|см|мм|дл|уп|пач|бан|пів|або)(?!\p{{L}}))");

    // A half or a second amount: "2 з половиною", "2 яйця і 3 жовтки", "по 1 шт" (of each product).
    // A percentage is not an amount.
    private static readonly Regex SecondAmount = Make(
        @"\p{N}(?![0-9]*(?:[.,][0-9]+)?\s?%)|\+|^(?:і|й|та)(?!\p{L})|(?<!\p{L})по\s*$|(?<!\p{L})з (?:половиною|чвертю)(?!\p{L})");

    // The only bracketed amounts that do not change the total: the size of one piece.
    private const string Weight = @"[0-9]{1,4}(?:[.,][0-9]{1,3})?(?:\s*[-–—]\s*[0-9]{1,4}(?:[.,][0-9]{1,3})?)?\s*(?:г|гр|кг|мл|л)\.?";
    private static readonly Regex PieceNote = Make($@"\(\s*(?:по|приблизно|близько|≈|~)\s*{Weight}\s*\)");

    // After a count of pieces or cans a bare weight or volume says the same.
    private static readonly Regex BareNote = Make($@"\(\s*{Weight}\s*\)");
    private static readonly Regex Thousands = Make(@"^[1-9][0-9]{0,2}[.,][0-9]{3}$");

    public static IngredientLine Parse(string line)
    {
        var text = SingleLine(line);
        var unrecognised = new IngredientLine(line, text, 0, ToTaste, false);
        if (text.Length > MaxParsedLength)
        {
            return unrecognised;
        }

        try
        {
            return Read(line, text) ?? unrecognised;
        }
        catch (RegexMatchTimeoutException)
        {
            return unrecognised;
        }
    }

    /// <summary>Control and format characters (bidi overrides included) removed, white space collapsed.</summary>
    internal static string SingleLine(string text)
    {
        var result = new StringBuilder(text.Length);
        var space = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
            {
                space = result.Length > 0;
                continue;
            }

            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format)
            {
                continue;
            }

            if (space)
            {
                result.Append(' ');
                space = false;
            }

            result.Append(rune.ToString());
        }

        return result.ToString();
    }

    private static IngredientLine? Read(string original, string text)
    {
        // List bullets need a space after them, so "-5 г" is not read as 5 g.
        text = text.TrimEnd(' ', '.', ';', ',');
        while (text.Length > 1 && "•*·▪●◦–—-".Contains(text[0]) && text[1] == ' ')
        {
            text = text[2..];
        }

        var match = AmountFirst.Match(text);
        if (!match.Success)
        {
            match = NameFirst.Match(text);
        }

        if (match.Success)
        {
            var unit = ReadUnit(match);
            return ReadQuantity(match) is { } quantity && ReadName(match, unit) is { } name
                && (unit != null || (quantity <= MaxCount && !OtherMeasure.IsMatch(WithoutNotes(name, unit))))
                ? new IngredientLine(original, name, quantity, unit ?? "шт", true)
                : null;
        }

        if (text.Any(char.IsNumber))
        {
            return null;
        }

        if (First(text, TasteFirst, TasteLast) is { } taste && ReadName(taste, ToTaste) is { } tasted)
        {
            return new IngredientLine(original, tasted, 0, ToTaste, true);
        }

        return First(text, PinchFirst, PinchLast) is { } pinch && ReadName(pinch, "щіпка") is { } pinched
            ? new IngredientLine(original, pinched, 1, "щіпка", true)
            : null;
    }

    private static Match? First(string text, params Regex[] patterns) =>
        patterns.Select(pattern => pattern.Match(text)).FirstOrDefault(match => match.Success);

    private static string? ReadName(Match match, string? unit)
    {
        var name = match.Groups["name"].Value.Trim(' ', ',', ';', ':', '–', '—', '-');
        var valid = name.Length > 0
            && (char.IsLetter(name[0]) || "«“\"'(".Contains(name[0]))
            && name.Any(char.IsLetter)
            && !char.IsNumber(name[^1])
            && !NotAName.IsMatch(name.ToLowerInvariant())
            && !SecondAmount.IsMatch(WithoutNotes(name, unit));
        return valid ? char.ToUpperInvariant(name[0]) + name[1..] : null;
    }

    private static string WithoutNotes(string name, string? unit)
    {
        name = PieceNote.Replace(name, " ");
        return unit is null or "банка" ? BareNote.Replace(name, " ") : name;
    }

    private static string? ReadUnit(Match match)
    {
        for (var i = 0; i < Units.Length; i++)
        {
            if (match.Groups[$"u{i}"].Success)
            {
                return Units[i].Unit;
            }
        }

        return null;
    }

    private static double? ReadQuantity(Match match)
    {
        var low = Value(match.Groups["a"].Value);
        var high = match.Groups["b"].Success ? Value(match.Groups["b"].Value) : low;
        return low > 0 && high >= low && high <= MaxQuantity ? Math.Round(high, 3) : null;
    }

    private static double Value(string text)
    {
        var fraction = text[^1] switch
        {
            '½' => 0.5, '¼' => 0.25, '¾' => 0.75, '⅓' => 1.0 / 3, '⅔' => 2.0 / 3, '⅛' => 0.125, _ => 0
        };
        if (fraction > 0)
        {
            var whole = text[..^1].Trim();
            return fraction + (whole.Length > 0 ? Plain(whole) : 0);
        }

        var slash = text.IndexOf('/');
        if (slash < 0)
        {
            return Plain(text);
        }

        var parts = text[..slash].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var top = Plain(parts[^1]);
        var bottom = Plain(text[(slash + 1)..]);

        // "21/2" is 2<sup>1</sup>/<sub>2</sub> without its tags; a zero denominator fails here too.
        return top >= bottom ? 0 : (parts.Length == 2 ? Plain(parts[0]) : 0) + top / bottom;
    }

    // "1.000" and "1,500" may be a thousand or one: they count as 0, so the line is not recognised.
    private static double Plain(string text) =>
        !Thousands.IsMatch(text) && double.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;

    private static Regex Make(string pattern) =>
        new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
}
