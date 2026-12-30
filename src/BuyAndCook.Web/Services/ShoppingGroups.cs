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

    // By the rule's key; a product without a rule, or not listed here, is in Other.
    private static readonly Dictionary<string, string> ByProduct = new (string Name, string[] Products)[]
    {
        (Vegetables, new[] { "Цибуля", "Морква", "Буряк", "Капуста", "Картопля", "Часник", "Помідори", "Огірки", "Болгарський перець" }),
        (Meat, new[] { "М'ясо (свинина)", "Свиняча підчеревина" }),
        (Dairy, new[] { "Вершковий сир", "Фета", "Сир кисломолочний 5%", "Яйця", "Молоко", "Вершкове масло" }),
        (Staples, new[] { "Оливкова олія", "Соняшникова олія", "Квасоля", "Томатна паста", "Рис", "Родзинки", "Ванільний цукор", "Цукор", "Борошно", "Манка", "Розпушувач", "Оливки", "Лимонний сік" }),
        (Spices, new[] { "Сіль", "Перець чорний", "Лавровий лист", "Орегано" }),
    }.SelectMany(group => group.Products.Select(product => (Product: product, group.Name))).ToDictionary(pair => pair.Product, pair => pair.Name);

    public static string Of(Ingredient item) =>
        IngredientNeeds.Build(new[] { item }).FirstOrDefault() is { } need && ByProduct.TryGetValue(need.Rule.Key, out var group)
            ? group
            : Other;

    /// <summary>The groups that have lines, in their fixed order; the lines keep the order of the list.</summary>
    public static IReadOnlyList<ShoppingGroup> Group(IEnumerable<(Ingredient Item, List<Recipe> Recipes)> lines) =>
        lines.GroupBy(line => Of(line.Item))
            .OrderBy(group => Array.IndexOf(Order, group.Key))
            .Select(group => new ShoppingGroup(group.Key, group.ToList()))
            .ToList();
}
