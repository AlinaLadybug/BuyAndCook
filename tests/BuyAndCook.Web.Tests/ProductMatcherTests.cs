using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Silpo;

namespace BuyAndCook.Web.Tests;

public class ProductMatcherTests
{
    private static IngredientNeed Need(string name, double quantity, string unit) =>
        IngredientNeeds.Build(new[] { new Ingredient(name, quantity, unit) }).Single();

    private static SilpoProduct Pack(string name, decimal price, string pack, decimal stock = 50) =>
        new(name, name, price, stock, true, false, 1, pack, "c", "b");

    private static SilpoProduct Weighted(string name, decimal pricePerKg, decimal step, decimal stock = 50) =>
        new(name, name, pricePerKg, stock, true, true, step, "100г", "c", "b");

    [Theory]
    [InlineData("Квасоля", 500, "г", "Квасоля біла", "400г", 2)]
    [InlineData("Молоко", 500, "мл", "Молоко 2,5%", "900мл", 1)]
    [InlineData("Рис", 1.2, "кг", "Рис довгий", "1кг", 2)]
    [InlineData("Яйця", 11, "шт", "Яйця курячі С1", "10шт", 2)]
    [InlineData("Цибуля", 250, "г", "Цибуля ріпчаста", "3шт", 1)]
    [InlineData("Цукор", 2, "ст. л.", "Цукор білий", "0,5 кг", 1)]
    public void Packs_are_rounded_up(string name, double amount, string unit, string product, string pack, int expected)
    {
        var choice = Assert.Single(ProductMatcher.Rank(Need(name, amount, unit), new[] { Pack(product, 10, pack) }));
        Assert.Equal(expected, choice.Quantity);
        Assert.False(choice.QuantityIsGuess);
    }

    [Fact]
    public void Weighted_goods_are_rounded_up_to_the_store_step_in_kilograms()
    {
        var choice = ProductMatcher.Rank(Need("Морква", 250, "г"), new[] { Weighted("Морква мита", 40, 0.2m) }).Single();
        Assert.Equal(0.4m, choice.Quantity);
        Assert.Equal(16m, choice.Cost);
    }

    [Fact]
    public void Cloves_of_garlic_become_one_small_step_of_fresh_garlic()
    {
        var ranked = ProductMatcher.Rank(Need("Часник", 4, "зубчики"), new[] { Pack("Часник сушений", 5, "15г"), Weighted("Часник", 160, 0.1m) });
        Assert.Equal("Часник", ranked.Single().Product.Name);
        Assert.Equal(0.1m, ranked.Single().Quantity);
    }

    [Fact]
    public void A_different_vegetable_or_a_processed_one_never_wins_by_price()
    {
        var ranked = ProductMatcher.Rank(Need("Капуста", 400, "г"), new[]
        {
            Weighted("Капуста пекінська", 5, 0.5m), Pack("Капуста квашена", 5, "500г"), Weighted("Капуста білоголова", 25, 2)
        });
        Assert.Equal("Капуста білоголова", ranked.Single().Product.Name);
    }

    [Fact]
    public void Similar_words_are_not_the_ingredient()
    {
        Assert.Empty(ProductMatcher.Rank(Need("Рис", 500, "г"), new[] { Pack("Вино рислінг", 90, "750мл") }));
        Assert.Empty(ProductMatcher.Rank(Need("Борошно", 500, "г"), new[] { Pack("Печиво вівсяне", 90, "300г") }));
        Assert.Empty(ProductMatcher.Rank(Need("Морква", 100, "г"), new[] { Pack("Пюре Gerber морква", 30, "80г") }));
    }

    [Fact]
    public void Cheapest_for_the_needed_amount_wins_not_the_cheapest_pack()
    {
        var ranked = ProductMatcher.Rank(Need("Родзинки", 300, "г"), new[] { Pack("Родзинки малі", 30, "100г"), Pack("Родзинки великі", 60, "300г") });
        Assert.Equal("Родзинки великі", ranked[0].Product.Name);
    }

    [Theory]
    [InlineData("Квасоля", "Квасоля чорна сушена", "Квасоля Kwidzyn біла")]
    [InlineData("Помідори", "Томат гілка", "Помідори «Повна Чаша»® малосольні")]
    [InlineData("Цукор", "Цукор Diamant білий кристалічний", "Цукор Diamant пресований")]
    [InlineData("М'ясо", "Свинячий Кострець з окісту охолоджений", "Свинина «Родинний смак» тушкована ж/б")]
    [InlineData("Свиняча підчеревина", "Підчеревина свиняча охолоджена", "Підчеревина Український МК з травами с/в м/в")]
    public void Real_store_names_that_once_fooled_the_matcher(string ingredient, string right, string wrong) =>
        Assert.Equal(right, ProductMatcher.Rank(Need(ingredient, 300, "г"), new[] { Pack(wrong, 1, "300г"), Pack(right, 90, "300г") }).Single().Product.Name);

    [Fact]
    public void Products_without_enough_stock_are_not_offered() =>
        Assert.Empty(ProductMatcher.Rank(Need("Квасоля", 500, "г"), new[] { Pack("Квасоля біла", 10, "400г", stock: 1) }));

    [Fact]
    public void An_unreadable_pack_size_is_flagged() =>
        Assert.True(ProductMatcher.Rank(Need("Фета", 250, "г"), new[] { Pack("Сир фета", 90, "") }).Single().QuantityIsGuess);

    [Fact]
    public void Recipe_spellings_merge_and_basics_are_marked()
    {
        var needs = IngredientNeeds.Build(new[]
        {
            new Ingredient("Яйце", 1, "шт"), new Ingredient("Яйця", 3, "шт"),
            new Ingredient("Цибуля", 250, "г"), new Ingredient("Цибуля", 1, "шт"),
            new Ingredient("Сіль", 1, "ч. л."), new Ingredient("Олія для смаження", 2, "ст. л."),
            new Ingredient("Окріп", 1, "л"), new Ingredient("Перець чорний", 1, "ч. л."), new Ingredient("Болгарський перець", 1, "шт")
        });
        Assert.Equal(4, needs.Single(need => need.Name == "Яйця").Amount);
        Assert.Equal(350, needs.Single(need => need.Name == "Цибуля").Amount);
        Assert.Equal(
            new[] { "Вода", "Перець чорний", "Соняшникова олія", "Сіль" },
            needs.Where(need => need.Rule.Pantry).Select(need => need.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Saved_search_words_replace_the_built_in_ones()
    {
        var need = IngredientNeeds.Build(new[] { new Ingredient("М'ясо", 500, "г") }, new Dictionary<string, string> { ["М'ясо (свинина)"] = "яловичина" }).Single();
        Assert.Equal("Яловичина лопатка", ProductMatcher.Rank(need, new[] { Weighted("Свинина", 1, 0.5m), Weighted("Яловичина лопатка", 300, 0.5m) }).Single().Product.Name);
    }

    [Fact]
    public async Task Every_bundled_recipe_ingredient_has_a_rule()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "wwwroot", "data", "recipes.json");
        using var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var ingredients = json.RootElement.GetProperty("recipes").EnumerateArray()
            .SelectMany(recipe => recipe.GetProperty("ingredients").EnumerateArray())
            .Select(item => new Ingredient(item.GetProperty("name").GetString()!, item.GetProperty("quantity").GetDouble(), item.GetProperty("unit").GetString()!));
        Assert.All(IngredientNeeds.Build(ingredients), need =>
        {
            Assert.NotEqual("", need.Rule.Ingredient);
            Assert.NotNull(need.Amount);
        });
    }
}
