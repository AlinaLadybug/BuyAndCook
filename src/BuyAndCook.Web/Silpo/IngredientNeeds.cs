using System.Globalization;
using System.Text.RegularExpressions;
using BuyAndCook.Application.Services;
using BuyAndCook.Domain.Models;

namespace BuyAndCook.Web.Silpo;

/// <summary>
/// How a recipe ingredient is looked up in the store. Terms match the start of a word in the product
/// name; "=рис" matches the whole word only, so it does not catch "рислінг".
/// </summary>
public sealed record IngredientRule(
    string Key,
    string Ingredient,
    string Query,
    string[] Must,
    string[]? Not = null,
    string[]? Prefer = null,
    decimal? PieceGrams = null,
    decimal? PackPieceGrams = null,
    bool Pantry = false,
    IngredientRule? Substitute = null);

/// <summary>
/// Amount is grams (millilitres count as grams) unless InPieces; null when the unit is unknown.
/// Bought: every line of this product is ticked in the shopping list.
/// </summary>
public sealed record IngredientNeed(
    IngredientRule Rule,
    string Name,
    string AmountText,
    decimal? Amount,
    bool InPieces,
    bool Bought = false);

public static class IngredientNeeds
{
    private static readonly string[] Canned =
        { "консерв", "стерил", "марин", "солен", "солон", "=ж", "томатн", "соус", "салат", "малосол", "верес", "bonduelle", "бондюель" };

    private static readonly string[] Cured = { "копчен", "варен", "запечен", "ковбас", "сосис", "паштет", "сало", "в'ялен", "сиров'ялен", "сирокопчен", "тушкован", "=ж", "=с", "=м" };

    private static readonly IngredientRule Pork = new("М'ясо (свинина)", "^м'ясо", "свинина", new[] { "свин" },
        Cured.Concat(new[] { "підчерев", "вух", "ніжк", "ребр", "печінк", "язик", "шкур" }).ToArray());

    // Order matters: the first rule whose Ingredient pattern matches wins.
    private static readonly IngredientRule[] Rules =
    {
        new("Вода", "^(вода|окріп)", "вода питна негазована", new[] { "вода" }, new[] { "газован", "сильногаз", "слабогаз" }, Pantry: true),
        new("Сіль", "^сіль", "сіль кухонна", new[] { "сіль" }, new[] { "ванн", "посудом" }, Pantry: true),
        new("Перець чорний", "перець.*чорн|чорн.*перець", "перець чорний мелений", new[] { "перець", "чорн" }, Pantry: true),
        new("Оливкова олія", "оливк.*олі|олі.*оливк", "олія оливкова", new[] { "олія", "оливк" }, Pantry: true),
        new("Соняшникова олія", "олія", "олія соняшникова", new[] { "олія", "соняшник" }, Pantry: true),

        new("Квасоля", "^квасол", "квасоля суха", new[] { "квасол" }, Canned.Concat(new[] { "стручк", "чилі", "kwidzyn", "пасивно", "парост" }).ToArray(), new[] { "суш", "сух" }),
        new("Свиняча підчеревина", "підчерев", "підчеревина свиняча", new[] { "підчерев" }, Cured, Substitute: Pork),
        Pork,
        new("Цибуля", "^цибул", "цибуля ріпчаста", new[] { "цибул" }, new[] { "зелен", "смажен", "марин", "шалот", "порей" }, new[] { "ріпчаст" }, 100, 100),
        new("Морква", "^моркв", "морква", new[] { "моркв" }, new[] { "корейськ", "варен", "відварен" }, null, 100, 100),
        new("Буряк", "^буряк", "буряк", new[] { "буряк" }, new[] { "варен", "відварен", "марин" }, null, 250, 250),
        new("Капуста", "^капуст", "капуста білоголова", new[] { "капуст" },
            new[] { "пекін", "цвітн", "брокол", "савойськ", "брюс", "кваш", "морськ", "червон", "корейськ", "марин", "журавлин", "перцем", "салат" }, new[] { "білоголов" }),
        new("Картопля", "^картопл", "картопля", new[] { "картопл" }, new[] { "фрі", "солодк", "заморож" }, null, 120, 120),
        new("Часник", "^часник", "часник", new[] { "часник" }, new[] { "гранул", "суш", "марин", "приправ", "сир", "сало", "хліб", "=зі" }, null, 5, 50),
        new("Лавровий лист", "лавр", "лавровий лист", new[] { "лавров" }, PieceGrams: 0.2m),
        new("Томатна паста", "томатн.*паст", "паста томатна", new[] { "паст", "томатн" }),
        new("Рис", "^рис$", "рис", new[] { "=рис" }, new[] { "повітр", "готов" }),
        new("Родзинки", "^родзинк", "родзинки", new[] { "родзинк" }, new[] { "шоколад" }),

        new("Вершковий сир", "вершков.*сир", "сир вершковий", new[] { "=сир", "вершков|крем" }, new[] { "плавлен" }),
        new("Фета", "^фета", "фета", new[] { "фет" }, Substitute: new("Бринза", "", "бринза", new[] { "бринз" })),
        new("Сир кисломолочний 5%", "^сир( |$)", "сир кисломолочний 5%", new[] { "=сир", "кисломолочн" }, new[] { "десерт" }, new[] { "=5" }),
        new("Яйця", "^яйц", "яйця курячі", new[] { "яйц", "куряч" }),
        new("Ванільний цукор", "ваніль.*цукор", "цукор ванільний", new[] { "цукор", "ваніль" }),
        new("Цукор", "^цукор", "цукор білий", new[] { "цукор" }, new[] { "ваніл", "тростин", "пудр", "коричн", "рафін", "прес" }),
        new("Борошно", "^борошн", "борошно пшеничне", new[] { "борошн", "пшенич" }, new[] { "цільнозерн" }),
        new("Манка", "^манк", "крупа манна", new[] { "манн|манк" }, new[] { "каша", "кускус" }),
        new("Молоко", "^молоко", "молоко", new[] { "молоко" }, new[] { "згущ", "кокос", "мигдал", "вівсян", "соєв", "сух", "рослин", "шоколад", "дитяч" }),
        new("Вершкове масло", "вершков.*масл|масл.*вершков", "масло вершкове", new[] { "масло" }, new[] { "шоколад", "арахіс" }),
        new("Розпушувач", "^розпуш", "розпушувач тіста", new[] { "розпуш" }),

        new("Помідори", "^(помідор|томат)", "помідор", new[] { "помідор|томат" }, Canned.Concat(new[] { "паст", "сік", "в'ялен", "сушен" }).ToArray(), null, 120, 120),
        new("Огірки", "^огір", "огірок", new[] { "огір" }, Canned.Append("вода").ToArray(), null, 100, 100),
        new("Болгарський перець", "болгар.*перець|перець.*солодк", "перець солодкий", new[] { "перець" }, Canned.Concat(new[] { "чорн", "мелен", "чилі", "гострий", "духмян", "запашн" }).ToArray(), null, 180, 180),
        new("Оливки", "^оливк", "оливки", new[] { "оливк" }, new[] { "олія" }),
        new("Лимонний сік", "лимон.*сік|сік.*лимон", "сік лимонний", new[] { "=сік", "лимон" }, new[] { "яблуч", "шот" },
            Substitute: new("Лимон", "", "лимон", new[] { "=лимон" }, new[] { "вода", "журавлин", "чай", "сік" })),
        new("Орегано", "^орегано", "орегано", new[] { "орегано" }, new[] { "брускет" }),
    };

    private static readonly Regex Words = new(@"[\p{L}\p{N}']+", RegexOptions.Compiled);

    /// <summary>Needs of the open lines, then of the products that have ticked lines only.</summary>
    public static IReadOnlyList<IngredientNeed> Build(
        IEnumerable<Ingredient> open,
        IEnumerable<Ingredient> ticked,
        IReadOnlyDictionary<string, string>? savedQueries = null)
    {
        var needs = Build(open, savedQueries);
        var wanted = needs.Select(need => need.Rule.Key).ToHashSet();
        return needs.Concat(Build(ticked, savedQueries)
                .Where(need => !wanted.Contains(need.Rule.Key))
                .Select(need => need with { Bought = true }))
            .ToList();
    }

    /// <summary>Merges a shopping list into store needs: "Яйце 1 шт" + "Яйця 3 шт" become one line.</summary>
    public static IReadOnlyList<IngredientNeed> Build(
        IEnumerable<Ingredient> ingredients,
        IReadOnlyDictionary<string, string>? savedQueries = null)
    {
        var parsed = ingredients.Where(item => !string.IsNullOrWhiteSpace(item.Name)).Select(item =>
        {
            var rule = FindRule(item.Name);
            var (amount, pieces) = ToBase(item, rule);
            return (item, rule, amount, pieces);
        }).ToList();

        // Different names can share a rule ("Сіль", "Сіль морська"): an unknown amount must not add a second line.
        var quantified = parsed.Where(entry => entry.item.Quantity > 0).Select(entry => entry.rule.Key).ToHashSet();

        return parsed
            .Where(entry => entry.item.Quantity > 0 || !quantified.Contains(entry.rule.Key))
            .GroupBy(entry => (entry.rule.Key, entry.pieces, known: entry.amount.HasValue))
            .Select(group =>
            {
                var rule = group.First().rule;
                if (savedQueries != null && savedQueries.TryGetValue(rule.Key, out var query))
                {
                    rule = WithQuery(rule, query);
                }

                return new IngredientNeed(
                    rule,
                    rule.Key,
                    string.Join(" + ", group.Select(entry => FormatAmount(entry.item))),
                    // A scaled third is 1.666666666667 pieces: without the rounding 200 g would read as a bit more
                    // and take one more step or pack.
                    group.Key.known ? Math.Round(group.Sum(entry => entry.amount!.Value), 6) : null,
                    group.Key.pieces);
            })
            .ToList();
    }

    /// <summary>A guest's own search words replace the name filters but keep the piece weights.</summary>
    public static IngredientRule WithQuery(IngredientRule rule, string query) => rule with
    {
        Query = query.Trim(),
        Must = GenericTerms(query),
        Not = null,
        Prefer = null,
        Substitute = null
    };

    public static string Normalize(string text) =>
        text.Trim().ToLowerInvariant().Replace('’', '\'').Replace('ʼ', '\'').Replace('‘', '\'').Replace('`', '\'');

    public static IReadOnlyList<string> SplitWords(string text) =>
        Words.Matches(Normalize(text)).Select(match => match.Value).ToList();

    private static IngredientRule FindRule(string name)
    {
        var normalized = Normalize(name);
        return Rules.FirstOrDefault(rule => Regex.IsMatch(normalized, rule.Ingredient))
            ?? new IngredientRule(name.Trim(), string.Empty, name.Trim(), GenericTerms(name));
    }

    private static string[] GenericTerms(string text) => SplitWords(text)
        .Where(word => word.Length >= 3 && !char.IsDigit(word[0]))
        .Select(word => word.Length == 3 ? "=" + word : word[..Math.Max(3, word.Length - 2)])
        .ToArray();

    private static (decimal? Amount, bool Pieces) ToBase(Ingredient item, IngredientRule rule)
    {
        if (item.Quantity <= 0)
        {
            return (null, false);
        }

        var quantity = (decimal)item.Quantity;
        var unit = Normalize(item.Unit).Replace(".", "").Replace(" ", "");
        return unit switch
        {
            "г" or "мл" => (quantity, false),
            "кг" or "л" => (quantity * 1000, false),
            "чл" => (quantity * 5, false),
            "стл" => (quantity * 15, false),
            _ when unit.StartsWith("щіп") => (quantity, false),
            _ when unit == "шт" || unit.StartsWith("зубч") => rule.PieceGrams is { } grams
                ? (quantity * grams, false)
                : (quantity, true),
            _ => (null, false)
        };
    }

    private static string FormatAmount(Ingredient item)
    {
        if (item.Quantity <= 0)
        {
            return item.Unit;
        }

        var (mark, shown) = ServingsScale.Show((decimal)item.Quantity);
        return $"{mark}{shown.ToString("0.##", CultureInfo.GetCultureInfo("uk-UA"))} {item.Unit}".Trim();
    }
}
