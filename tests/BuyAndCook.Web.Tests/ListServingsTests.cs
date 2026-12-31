using BuyAndCook.Application.Services;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Services;
using BuyAndCook.Web.Data;
using BuyAndCook.Web.Silpo;
using Microsoft.AspNetCore.Identity;

namespace BuyAndCook.Web.Tests;

// The shopping list counts a dish of a calendar day for the servings chosen there.
public sealed class ListServingsTests
{
    private static Recipe Dish(string id, int? servings, params Ingredient[] ingredients) =>
        new(id, ingredients.ToList()) { Id = id, Servings = servings };

    private static CalendarEntry Entry(string recipeId, int servings, int day = 1, Meal meal = Meal.Lunch) =>
        new() { UserId = "a", Date = new DateOnly(2027, 1, day), Meal = meal, RecipeId = recipeId, Servings = servings };

    private static List<Ingredient> List(IEnumerable<Recipe> recipes, string[] plan, params CalendarEntry[] days) =>
        new ShoppingListGenerator().GenerateShoppingList(new ToBuy(plan, days).Dishes(recipes));

    private static string[] Shown(IEnumerable<Ingredient> lines) => lines.Select(RecipeText.Amount).ToArray();

    [Fact]
    public void Each_entry_of_a_repeated_recipe_is_counted_for_its_own_servings()
    {
        var pancakes = Dish("p", 4, new("Борошно", 800, "г"), new("Молоко", 0.5, "л"), new("Сіль", 0, "за смаком"));

        var lines = List([pancakes], [], Entry("p", 2), Entry("p", 3, 2), Entry("p", 1, 2, Meal.Dinner));

        // 400 + 600 + 200 г; 250 + 375 + 125 мл.
        Assert.Equal(["1,2 кг", "750 мл", "за смаком"], Shown(lines));
    }

    [Fact]
    public void A_planned_recipe_and_one_without_servings_count_whole()
    {
        var known = Dish("k", 4, new Ingredient("Рис", 400, "г"));
        var unknown = Dish("u", null, new Ingredient("Гречка", 300, "г"));
        var toBuy = new ToBuy(["k"], [Entry("k", 2), Entry("u", 2), Entry("u", 5, 2)]);

        Assert.Equal(["600 г", "600 г"], Shown(List([known, unknown], ["k"], toBuy.Days.ToArray())));
        Assert.Equal("Порції в рецепті не вказані, тому пораховано весь рецепт: u.", toBuy.WholeRecipesNote([known, unknown]));
        // A planned dish has no chosen servings to miss.
        Assert.Equal("", new ToBuy(["u"], []).WholeRecipesNote([unknown]));
    }

    [Fact]
    public void Thirds_are_summed_before_anything_is_rounded()
    {
        var soup = Dish("s", 3, new Ingredient("Вода", 1000, "мл"), new Ingredient("Яйця", 1, "шт"));

        var line = List([soup], [], Entry("s", 1), Entry("s", 1, 2), Entry("s", 1, 3));
        Assert.Equal(["1 л", "1 шт"], Shown(line));
        Assert.Equal(["≈666,67 мл", "≈0,67 шт"], Shown(List([soup], [], Entry("s", 1), Entry("s", 1, 2))));
    }

    [Theory]
    [InlineData(0.05, "пучок", "менше 0,01 пучка")]
    [InlineData(0.1, "г", "≈0,01 г")]
    [InlineData(3, "зубчики", "0,15 зубчика")]
    public void A_small_amount_never_turns_into_nothing(double quantity, string unit, string shown)
    {
        var lines = List([Dish("d", 20, new Ingredient("Щось", quantity, unit))], [], Entry("d", 1));

        Assert.Equal(shown, Assert.Single(Shown(lines)));
        // The panel of the recipe says the same.
        var (mark, item) = ServingsScale.Scale(new Ingredient("Щось", quantity, unit), 20, 1);
        Assert.Equal(shown, mark + RecipeText.Amount(item));
        Assert.Equal(shown, Assert.Single(IngredientNeeds.Build(lines)).AmountText);
    }

    [Fact]
    public async Task A_ticked_line_opens_again_when_the_servings_of_its_dish_grow()
    {
        using var database = new TestDatabase();
        await using (var db = database.CreateDbContext())
        {
            db.Users.Add(new IdentityUser { Id = "a" });
            await db.SaveChangesAsync();
        }

        var store = new UserStore(database);
        var recipe = Dish("d", 3, new Ingredient("Борошно", 1000, "г"));
        var date = new DateOnly(2027, 1, 1);
        async Task<Ingredient> LineAsync(int servings)
        {
            await store.SetCalendarEntryAsync("a", date, Meal.Lunch, "d", servings);
            await store.AddListDayAsync("a", date);
            return Assert.Single(new ShoppingListGenerator().GenerateShoppingList((await store.GetToBuyAsync("a")).Dishes([recipe])));
        }

        await store.SetTickAsync("a", await LineAsync(4));
        async Task<bool> TickedAsync(int servings) =>
            UserStore.IsTicked(await store.GetTicksAsync("a"), await LineAsync(servings));

        Assert.True(await TickedAsync(4));
        Assert.True(await TickedAsync(2));
        Assert.False(await TickedAsync(5));
    }

    // What goes to the cart, through the list and the store needs as the Silpo page does it.
    private static decimal Bought(SilpoProduct product, int written, int chosen, params Ingredient[] ingredients)
    {
        var recipes = ingredients.Select((item, i) => Dish($"d{i}", written, item)).ToList();
        var lines = List(recipes, [], recipes.Select(recipe => Entry(recipe.Id, chosen)).ToArray());
        return ProductMatcher.Rank(Assert.Single(IngredientNeeds.Build(lines)), [product]).Single().Quantity;
    }

    private static SilpoProduct Weighted(string name, decimal step) => new(name, name, 100, 1000, true, true, step, "100г", "c", "b");

    private static SilpoProduct Pack(string name, string size) => new(name, name, 10, 1000, true, false, 1, size, "c", "b");

    [Fact]
    public void Noise_of_a_scaled_amount_buys_nothing_more()
    {
        // 2 × 5/6 = 1⅔ tomatoes of 120 g: 200 g.
        Assert.Equal(0.2m, Bought(Weighted("Помідор", 0.1m), 6, 5, new Ingredient("Помідори", 2, "шт")));
        // ⅔ of a 15 g spoon: 10 g.
        Assert.Equal(1m, Bought(Pack("Розпушувач тіста", "10г"), 6, 4, new Ingredient("Розпушувач", 1, "ст. л.")));
        // Three thirds of 200 g under three names of one product.
        Assert.Equal(0.2m, Bought(Weighted("Цибуля ріпчаста", 0.2m), 3, 1, new Ingredient("Цибуля", 200, "г"),
            new Ingredient("Цибуля біла", 200, "г"), new Ingredient("Цибуля жовта", 200, "г")));
        // A real need above the step still takes the next one.
        Assert.Equal(0.4m, Bought(Weighted("Цибуля ріпчаста", 0.2m), 1, 1, new Ingredient("Цибуля", 200.001, "г")));
    }

    [Fact]
    public void Whole_pieces_for_any_servings_buy_what_the_exact_fraction_needs()
    {
        for (var pieces = 1; pieces <= 12; pieces++)
        for (var written = 1; written <= 12; written++)
        for (var chosen = 1; chosen <= 12; chosen++)
        {
            // pieces × chosen / written tomatoes of 120 g, in steps of 100 g and packs of 3.
            var grams = 120 * pieces * chosen;
            var steps = (grams + 100 * written - 1) / (100 * written);
            var packs = (pieces * chosen + 3 * written - 1) / (3 * written);
            var tomatoes = new Ingredient("Помідори", pieces, "шт");
            var at = $"{pieces} шт, {written} -> {chosen}";

            Assert.True(steps * 0.1m == Bought(Weighted("Помідор", 0.1m), written, chosen, tomatoes), at);
            Assert.True(packs == Bought(Pack("Помідор", "3шт"), written, chosen, tomatoes), at);
        }
    }
}
