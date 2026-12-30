using BuyAndCook.Application.Services;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Silpo;

namespace BuyAndCook.Web.Tests;

public sealed class ShoppingListTests
{
    private static readonly ShoppingListGenerator Generator = new();

    // Each ingredient in a recipe of its own.
    private static List<Ingredient> List(params Ingredient[] ingredients) =>
        Generator.GenerateShoppingList(ingredients.Select(item => new Recipe("r", new() { item })));

    private static (double, string) Sum(double first, string firstUnit, double second, string secondUnit)
    {
        var line = Assert.Single(List(new("Борошно", first, firstUnit), new("Борошно", second, secondUnit)));
        return (line.Quantity, line.Unit);
    }

    [Theory]
    [InlineData(500, "г", 1, "кг", 1.5, "кг")]
    [InlineData(200, "г", 0.3, "кг", 500, "г")]
    [InlineData(400, "г", 600, "г", 1, "кг")]
    [InlineData(0.1, "кг", 0.2, "кг", 300, "г")]
    [InlineData(500, "мл", 1, "л", 1.5, "л")]
    [InlineData(250, "мл", 0.25, "л", 500, "мл")]
    [InlineData(0.1, "шт", 0.2, "шт", 0.3, "шт")]
    [InlineData(1, "зубчик", 1, "зубчики", 2, "зубчики")]
    [InlineData(2, "зубчики", 3, "зубчиків", 5, "зубчиків")]
    [InlineData(20, "зубчиків", 1, "зубчик", 21, "зубчик")]
    [InlineData(1, "зубчик", 0.5, "зубчика", 1.5, "зубчика")]
    [InlineData(1, "щіпка", 1, "щіпки", 2, "щіпки")]
    [InlineData(4, "щіпки", 1, "Щіпка", 5, "щіпок")]
    [InlineData(1, "пучок", 2, "пучки", 3, "пучки")]
    [InlineData(6, "пучків", 6, "пучок", 12, "пучків")]
    [InlineData(1, "банка", 1, "банки", 2, "банки")]
    [InlineData(1, "ст. л.", 2, " СТ. Л. ", 3, "ст. л.")]
    public void Compatible_amounts_are_summed(double first, string firstUnit, double second, string secondUnit, double quantity, string unit) =>
        Assert.Equal((quantity, unit), Sum(first, firstUnit, second, secondUnit));

    [Theory]
    [InlineData("г", "мл")]
    [InlineData("кг", "л")]
    [InlineData("шт", "г")]
    [InlineData("ч. л.", "ст. л.")]
    [InlineData("ч. л.", "мл")]
    [InlineData("склянка", "мл")]
    [InlineData("зубчик", "шт")]
    [InlineData("щіпка", "пучок")]
    public void Units_without_a_known_factor_stay_apart(string first, string second) =>
        Assert.Equal(2, List(new("Борошно", 1, first), new("Борошно", 1, second)).Count);

    [Theory]
    [InlineData("М'ясо", " м’ясо ")]
    [InlineData("М'ясо", "МʼЯСО")]
    [InlineData("М'ясо", "м‘ясо")]
    [InlineData("М'ясо", "м`ясо")]
    public void Names_that_differ_by_case_spaces_or_apostrophes_are_one(string first, string second)
    {
        var line = Assert.Single(List(new(first, 1, "г"), new(second, 2, " Г ")));

        Assert.Equal(("М'ясо", 3.0, "г"), (line.Name, line.Quantity, line.Unit));
    }

    [Theory]
    [InlineData("Сіль", "Сіль морська")]
    [InlineData("Яйце", "Яйця")]
    [InlineData("Олія", "Оливкова олія")]
    public void Different_names_stay_apart(string first, string second) =>
        Assert.Equal(2, List(new(first, 1, "г"), new(second, 1, "г")).Count);

    [Fact]
    public void An_unknown_amount_shows_its_unit()
    {
        Assert.Equal("за смаком Сіль", Assert.Single(List(new("Сіль", 0, "за смаком"), new("сіль", 0, "За смаком"))).ToString());
        Assert.Equal("щіпка Сіль", Assert.Single(List(new("Сіль", 0, "щіпки"), new("Сіль", 0, "щіпка"))).ToString());
    }

    [Fact]
    public void The_recipes_are_not_changed()
    {
        var first = new Ingredient(" Борошно ", 500, "г");
        var second = new Ingredient("борошно", 1, "кг");
        var cloves = new Ingredient("Часник", 5, "зубчики");

        Generator.GenerateShoppingList(new[] { new Recipe("a", new() { first, cloves }), new Recipe("b", new() { second }) });

        Assert.Equal((" Борошно ", 500.0, "г"), (first.Name, first.Quantity, first.Unit));
        Assert.Equal(("борошно", 1.0, "кг"), (second.Name, second.Quantity, second.Unit));
        Assert.Equal(("Часник", 5.0, "зубчики"), (cloves.Name, cloves.Quantity, cloves.Unit));
    }

    [Fact]
    public void Each_line_names_its_recipes_once()
    {
        var borscht = new Recipe("Борщ", new() { new("Сіль", 1, "г"), new("сіль", 2, "г"), new("Вода", 1, "л") });
        var salad = new Recipe("Салат", new() { new("Сіль", 0, "за смаком") });

        var lines = Generator.GenerateWithSources(new[] { borscht, salad });

        Assert.Equal(new[] { "Борщ", "Салат" }, lines.Single(line => line.Item.Name == "Сіль").Recipes.Select(recipe => recipe.Name));
        Assert.Equal(new[] { "Борщ" }, lines.Single(line => line.Item.Name == "Вода").Recipes.Select(recipe => recipe.Name));
    }

    [Theory]
    [InlineData("Картопля", 1, "кг", 500, "г", 1500, "1,5 кг")]
    [InlineData("Щось", 4, "щіпки", 1, "щіпка", 5, "5 щіпок")]
    public void The_store_needs_keep_the_amount(string name, double first, string firstUnit, double second, string secondUnit, int amount, string text)
    {
        var need = Assert.Single(IngredientNeeds.Build(List(new(name, first, firstUnit), new(name, second, secondUnit))));

        Assert.Equal(((decimal?)amount, text, false), (need.Amount, need.AmountText, need.InPieces));
    }
}
