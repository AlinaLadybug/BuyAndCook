using System.Text.RegularExpressions;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Silpo;

namespace BuyAndCook.Web.Services;

public sealed record ShoppingGroup(string Name, IReadOnlyList<(Ingredient Item, List<Recipe> Recipes)> Lines);

/// <summary>The shopping list by kind of product. <see cref="IngredientNeeds"/> says which product a line is.</summary>
public static class ShoppingGroups
{
    private const string Vegetables = "Овочі та фрукти";
    private const string Meat = "М'ясо та риба";
    private const string Dairy = "Молочне та яйця";
    private const string Staples = "Бакалія";
    private const string Spices = "Спеції та приправи";
    private const string Other = "Інше";

    private static readonly string[] Order = { Vegetables, Meat, Dairy, Staples, Spices, Other };

    // By the rule's key; a product without a rule, or not listed here, is found by the stems below.
    private static readonly Dictionary<string, string> ByProduct = new (string Name, string[] Products)[]
    {
        (Vegetables, new[] { "Цибуля", "Морква", "Буряк", "Капуста", "Картопля", "Часник", "Помідори", "Огірки", "Болгарський перець" }),
        (Meat, new[] { "М'ясо (свинина)", "Свиняча підчеревина" }),
        (Dairy, new[] { "Вершковий сир", "Фета", "Сир кисломолочний 5%", "Яйця", "Молоко", "Вершкове масло" }),
        (Staples, new[] { "Оливкова олія", "Соняшникова олія", "Квасоля", "Томатна паста", "Рис", "Родзинки", "Ванільний цукор", "Цукор", "Борошно", "Манка", "Розпушувач", "Оливки", "Лимонний сік" }),
        (Spices, new[] { "Сіль", "Перець чорний", "Лавровий лист", "Орегано" }),
    }.SelectMany(group => group.Products.Select(product => (Product: product, group.Name))).ToDictionary(pair => pair.Product, pair => pair.Name);

    // Word stems for products without a rule. A pattern matches from the start of a word; $ and (?!...)
    // keep look-alikes apart ("масло" and "маслини", "сир" and "сирий"). The first match wins.
    // These come before the rules: the powder, juice or dried form of a product is not the product.
    private static readonly (string Group, Regex Words)[] Forms =
    {
        (Spices, Words("приправ|спеці|суміш .*перц|паприк|цедр|лимонн\\w* кислот")),
        (Spices, Words("(?=.*\\b(сушен|мелен|молот|гранул|порошок))(?=.*\\b(часник|цибул|імбир|кріп|кропу|петрушк|базилік|м'ят|зелен|перець))")),
        (Spices, Words("сіль(?!\\w)")),
        (Staples, Words("крохмал|борошн|ча[йю](?!\\w)")),
        // The vegetable, though "червоний перець" alone is the spice.
        (Vegetables, Words("(?!.*\\b(мелен|молот|сушен))(?=.*\\bсолодк)(?=.*\\bперець)")),
        (Spices, Words("перець (черв|біл|духмян|запашн|мелен)|(червон|біл|духмян|запашн|мелен)\\w* перець")),
        (Staples, Words("сік$|соку$|повидл|варенн|джем|соус|сушен|в'ялен")),
    };

    private static readonly (string Group, Regex Words)[] Stems =
    {
        (Spices, Words("куркум|кориц|коріандр|кмин|тмин|гвоздик|мускат|ванілін|чебрец|розмарин|майоран|кардамон|шафран|зір[аи]$")),
        (Staples, Words("дріжд|сод[аи]$|крохмал|пшон|пшениц|греч|крупа|крупи|булгур|перлов|вівсян|пластівц|горох|сочевиц|нут$")),
        (Staples, Words("мак$|маку$|макарон|локшин|вермішел|спагет|сухар|хліб|батон|лаваш|печив|какао|шоколад|мед$|меду$|цукр|пудр")),
        (Staples, Words("оцет|оцту|горілк|вин[ои]$|коньяк|желатин|маслин|горіх|мигдал|кунжут|насінн|узвар|бульйон|майонез|кетчуп|гірчиц")),
        (Dairy, Words("сметан|кефір|вершк|йогурт|ряжанк|сироватк|бринз|пармезан|моцарел|сир(у|ок|ки)?$|жовтк|білк|масл[оа]$")),
        (Meat, Words("свин|ялович|телят|баранин|крол|кур(к|яч|ят|ин)|півень|півня|індич|качк|качин|гус(ак|ка|ят|яч)|фарш")),
        (Meat, Words("ребр|ребер|грудинк|бекон|шинк|ковбас|сосиск|сал[оа]$|смалец|смальц|печінк|серц|язик|кістк|філе")),
        (Meat, Words("риб|карас|короп|щук|судак|оселед|лосос|тунец|скумбр|хек|минтай|форел|креветк|кальмар")),
        (Vegetables, Words("капуст|огір|помідор|томат|морк|буряк|картопл|(солодк|болгар)\\w* перець|перець (солодк|болгар)")),
        (Vegetables, Words("цибул|часник|кабач|баклажан|цукіні|гарбуз|редис|редьк|хрін|селер|пастернак|гриб|печериц|шампіньйон|горошок|кукурудз|шпарагівк")),
        (Vegetables, Words("кріп|кропу|петрушк|зелен|кінз|базилік|м'ят|салат|руккол|щавел|шпинат|черемш|ревін|імбир")),
        (Vegetables, Words("яблу[кч]|груш|слив|виш[нео]|черешн|абрикос|персик|полуниц|суниц|малин|смородин|порічк|аґрус|чорниц|лохин|брусниц")),
        (Vegetables, Words("журавлин|калин|шовковиц|ягод|фрукт|виноград|лимон|апельсин|мандарин|банан|ківі|ананас|дин[яі]$|кавун")),
    };

    private static Regex Words(string stems) => new($@"\b(?:{stems})", RegexOptions.Compiled);

    public static string Of(Ingredient item)
    {
        var name = IngredientNeeds.Normalize(item.Name);
        if (Match(Forms) is { } form)
        {
            return form;
        }

        return IngredientNeeds.Build(new[] { item }).FirstOrDefault() is { } need && ByProduct.TryGetValue(need.Rule.Key, out var group)
            ? group
            : Match(Stems) ?? Other;

        string? Match((string Group, Regex Words)[] table) => table.FirstOrDefault(entry => entry.Words.IsMatch(name)).Group;
    }

    /// <summary>The groups that have lines, in their fixed order; the lines keep the order of the list.</summary>
    public static IReadOnlyList<ShoppingGroup> Group(IEnumerable<(Ingredient Item, List<Recipe> Recipes)> lines) =>
        lines.GroupBy(line => Of(line.Item))
            .OrderBy(group => Array.IndexOf(Order, group.Key))
            .Select(group => new ShoppingGroup(group.Key, group.ToList()))
            .ToList();
}
