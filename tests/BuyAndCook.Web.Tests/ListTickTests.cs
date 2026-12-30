using BuyAndCook.Application.Services;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Data;
using BuyAndCook.Web.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BuyAndCook.Web.Tests;

public sealed class ListTickTests : IDisposable
{
    private readonly TestDatabase _database = new();
    private readonly UserStore _store;

    public ListTickTests()
    {
        _store = new UserStore(_database);
        using var db = _database.CreateDbContext();
        db.Users.AddRange(new IdentityUser { Id = "a" }, new IdentityUser { Id = "b" });
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    // The line the generator makes of these amounts.
    private static Ingredient Line(params Ingredient[] ingredients) =>
        Assert.Single(new ShoppingListGenerator().GenerateShoppingList(new[] { new Recipe("r", ingredients.ToList()) }));

    private static Ingredient Flour(double quantity, string unit = "г") => Line(new Ingredient("Борошно", quantity, unit));

    private async Task<bool> TickedAsync(string userId, Ingredient line) =>
        UserStore.IsTicked(await _store.GetTicksAsync(userId), line);

    [Fact]
    public async Task Each_user_has_their_own_ticks_and_repeating_is_harmless()
    {
        await _store.SetTickAsync("a", Flour(500));
        await _store.SetTickAsync("a", Flour(500));
        await _store.SetTickAsync("b", Flour(100));
        await _store.RemoveTickAsync("b", ShoppingListGenerator.KeyOf(Flour(100)));
        await _store.RemoveTickAsync("b", ShoppingListGenerator.KeyOf(Flour(100)));

        Assert.Equal(500, Assert.Single(await _store.GetTicksAsync("a")).Value);
        Assert.Empty(await _store.GetTicksAsync("b"));
    }

    [Fact]
    public async Task The_same_tick_or_removal_twice_at_once_succeeds()
    {
        var lines = Enumerable.Range(0, 50).Select(i => new Ingredient($"p{i}", 1, "кг")).ToList();
        Task TwiceAsync(Func<Ingredient, Task> write) =>
            Task.WhenAll(lines.SelectMany(line => new[] { Task.Run(() => write(line)), Task.Run(() => write(line)) }));

        await TwiceAsync(line => _store.SetTickAsync("a", line));
        var ticks = await _store.GetTicksAsync("a");
        Assert.Equal(lines.Count, ticks.Count);
        Assert.All(ticks.Values, quantity => Assert.Equal(1000, quantity));
        await TwiceAsync(line => _store.RemoveTickAsync("a", ShoppingListGenerator.KeyOf(line)));
        Assert.Empty(await _store.GetTicksAsync("a"));
    }

    [Fact]
    public async Task A_tick_for_a_missing_account_still_fails() =>
        await Assert.ThrowsAsync<DbUpdateException>(() => _store.SetTickAsync("nobody", Flour(1)));

    [Fact]
    public async Task A_larger_amount_opens_the_line_again_until_it_is_ticked_again()
    {
        await _store.SetTickAsync("a", Flour(500));

        Assert.True(await TickedAsync("a", Flour(500)));
        Assert.True(await TickedAsync("a", Flour(200)));
        Assert.False(await TickedAsync("a", Flour(600)));
        Assert.False(await TickedAsync("b", Flour(500)));

        await _store.SetTickAsync("a", Flour(600));
        Assert.True(await TickedAsync("a", Flour(600)));
    }

    [Fact]
    public async Task A_smaller_amount_from_an_older_tab_does_not_lower_the_tick()
    {
        await _store.SetTickAsync("a", Flour(600));
        await _store.SetTickAsync("a", Flour(200));
        await _store.SetTickAsync("a", Flour(0));

        Assert.True(await TickedAsync("a", Flour(600)));

        await _store.RemoveTickAsync("a", ShoppingListGenerator.KeyOf(Flour(600)));
        await _store.SetTickAsync("a", Flour(0));
        Assert.False(await TickedAsync("a", Flour(200)));
        await _store.SetTickAsync("a", Flour(200));
        Assert.True(await TickedAsync("a", Flour(200)));
    }

    [Fact]
    public async Task An_unknown_amount_stays_ticked_while_it_stays_unknown()
    {
        await _store.SetTickAsync("a", Line(new Ingredient("Сіль", 0, "г")));

        Assert.True(await TickedAsync("a", Line(new Ingredient("сіль", 0, "г"))));
        Assert.False(await TickedAsync("a", Line(new Ingredient("Сіль", 5, "г"))));
    }

    [Theory]
    [InlineData("г", "кг")]
    [InlineData("мл", "л")]
    public async Task The_tick_survives_a_change_of_the_shown_unit(string small, string large)
    {
        await _store.SetTickAsync("a", Flour(1.5, large));

        Assert.True(await TickedAsync("a", Flour(900, small)));
        Assert.False(await TickedAsync("a", Line(new("Борошно", 1.5, large), new("борошно", 1, small))));
        Assert.Equal(1500, Assert.Single(await _store.GetTicksAsync("a")).Value);
    }

    [Fact]
    public void The_key_of_a_shown_line_is_the_key_it_was_summed_by()
    {
        foreach (var (quantity, unit, key) in new[]
        {
            (2.0, "кг", "г"), (2.0, "л", "мл"), (5.0, "зубчики", "зубчик"), (1.5, "пучка", "пучок"),
            (1.0, " СТ. Л. ", "ст. л."), (0.0, "кг", "кг"), (0.0, "за смаком", "за смаком")
        })
        {
            var source = new Ingredient(" М’ясо ", quantity, unit);
            Assert.Equal(("м'ясо", key), ShoppingListGenerator.KeyOf(source));
            Assert.Equal(("м'ясо", key), ShoppingListGenerator.KeyOf(Line(source)));
            Assert.Equal(ShoppingListGenerator.BaseQuantityOf(source), ShoppingListGenerator.BaseQuantityOf(Line(source)));
        }
    }

    [Fact]
    public async Task Ticks_of_lines_that_left_the_list_are_removed()
    {
        var rice = new Ingredient("Рис", 100, "г");
        await _store.SetTickAsync("a", Flour(500));
        await _store.SetTickAsync("a", rice);
        await _store.SetTickAsync("b", rice);

        await _store.RemoveStaleTicksAsync("a", new[] { ShoppingListGenerator.KeyOf(Flour(1)) });
        await _store.RemoveStaleTicksAsync("a", new[] { ShoppingListGenerator.KeyOf(Flour(1)) });

        Assert.Equal(ShoppingListGenerator.KeyOf(Flour(1)), Assert.Single(await _store.GetTicksAsync("a")).Key);
        Assert.Single(await _store.GetTicksAsync("b"));
    }

    [Fact]
    public async Task Deleting_the_account_deletes_its_ticks()
    {
        await _store.SetTickAsync("a", Flour(500));
        await _store.SetTickAsync("b", Flour(500));

        await using var db = _database.CreateDbContext();
        await db.Users.Where(user => user.Id == "a").ExecuteDeleteAsync();

        Assert.Equal("b", Assert.Single(await db.ListTicks.ToListAsync()).UserId);
    }

    [Fact]
    public async Task An_older_sqlite_file_gets_the_ticks_table()
    {
        using (var db = _database.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("DROP TABLE \"ListTicks\"");
        }

        await _store.AddToPlanAsync("a", "plov");
        using var services = new ServiceCollection()
            .AddSingleton<IDbContextFactory<AppDbContext>>(_database).BuildServiceProvider();

        services.InitializeDatabase();
        await _store.SetTickAsync("a", Flour(500));
        services.InitializeDatabase();

        Assert.True(await TickedAsync("a", Flour(500)));
        Assert.Equal(new[] { "plov" }, await _store.GetPlanAsync("a"));
    }

    [Theory]
    [InlineData("Цибуля", "Овочі та фрукти")]
    [InlineData("Болгарський перець", "Овочі та фрукти")]
    [InlineData("М’ясо", "М'ясо та риба")]
    [InlineData("Свиняча підчеревина", "М'ясо та риба")]
    [InlineData("Сир 5%", "Молочне та яйця")]
    [InlineData("Вершковий сир", "Молочне та яйця")]
    [InlineData("Яйце", "Молочне та яйця")]
    [InlineData("Олія для смаження", "Бакалія")]
    [InlineData("Ванільний цукор", "Бакалія")]
    [InlineData("Сіль морська", "Спеції та приправи")]
    [InlineData("Перець чорний", "Спеції та приправи")]
    [InlineData("Перець", "Інше")]
    [InlineData("Окріп", "Інше")]
    [InlineData("Щось", "Інше")]
    [InlineData("Масло", "Молочне та яйця")]
    [InlineData("Маслини чорні", "Бакалія")]
    [InlineData("Твердий сир", "Молочне та яйця")]
    [InlineData("Сирий горіх", "Бакалія")]
    [InlineData("Сметана 20%", "Молочне та яйця")]
    [InlineData("Філе індички", "М'ясо та риба")]
    [InlineData("Яловичий фарш", "М'ясо та риба")]
    [InlineData("Свіжа скумбрія", "М'ясо та риба")]
    [InlineData("Сало", "М'ясо та риба")]
    [InlineData("Салат айсберг", "Овочі та фрукти")]
    [InlineData("Зелена цибуля", "Овочі та фрукти")]
    [InlineData("Цибуля сушена", "Спеції та приправи")]
    [InlineData("Часник гранульований", "Спеції та приправи")]
    [InlineData("Свіжий кріп", "Овочі та фрукти")]
    [InlineData("Сушений кріп", "Спеції та приправи")]
    [InlineData("Червоний перець", "Спеції та приправи")]
    [InlineData("Перець болгарський червоний", "Овочі та фрукти")]
    [InlineData("Паприка копчена", "Спеції та приправи")]
    [InlineData("Приправа для курки", "Спеції та приправи")]
    [InlineData("Яблука", "Овочі та фрукти")]
    [InlineData("Яблучний оцет", "Бакалія")]
    [InlineData("Ягоди малини", "Овочі та фрукти")]
    [InlineData("Сушені вишні", "Бакалія")]
    [InlineData("Гречана крупа", "Бакалія")]
    [InlineData("Томатний сік", "Бакалія")]
    [InlineData("Солодкий перець", "Овочі та фрукти")]
    [InlineData("Квашені огірки", "Овочі та фрукти")]
    [InlineData("Картопляний крохмаль", "Бакалія")]
    [InlineData("Кукурудзяне борошно", "Бакалія")]
    [InlineData("Зелений чай", "Бакалія")]
    [InlineData("Часникова сіль", "Спеції та приправи")]
    [InlineData("Перець червоний солодкий", "Овочі та фрукти")]
    [InlineData("Перець червоний солодкий мелений", "Спеції та приправи")]
    [InlineData("Мелений солодкий перець", "Спеції та приправи")]
    [InlineData("Перець солодкий мелений", "Спеції та приправи")]
    [InlineData("Сушений солодкий перець", "Спеції та приправи")]
    [InlineData("", "Інше")]
    public void A_product_has_its_group(string name, string group) =>
        Assert.Equal(group, ShoppingGroups.Of(new Ingredient(name, 1, "г")));

    [Fact]
    public async Task Every_bundled_product_has_a_sensible_group_and_none_is_lost()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "data", "recipes.json");
        using var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var recipes = json.RootElement.GetProperty("recipes").EnumerateArray()
            .Select(recipe => new Recipe("r", recipe.GetProperty("ingredients").EnumerateArray()
                .Select(item => new Ingredient(item.GetProperty("name").GetString()!, item.GetProperty("quantity").GetDouble(), item.GetProperty("unit").GetString()!))
                .ToList()));
        var lines = new ShoppingListGenerator().GenerateWithSources(recipes);

        var groups = ShoppingGroups.Group(lines);

        Assert.Equal(new[] { "Овочі та фрукти", "М'ясо та риба", "Молочне та яйця", "Бакалія", "Спеції та приправи", "Інше" }, groups.Select(group => group.Name));
        Assert.Equal(lines.Count, groups.Sum(group => group.Lines.Count));
        Assert.Equal(lines.Select(line => line.Item).ToHashSet(), groups.SelectMany(group => group.Lines).Select(line => line.Item).ToHashSet());
        // Only water is not something to sort.
        Assert.Equal(new[] { "Вода", "Окріп" }, groups[^1].Lines.Select(line => line.Item.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Empty_groups_are_left_out() =>
        Assert.Equal("Бакалія", Assert.Single(ShoppingGroups.Group(new[] { (new Ingredient("Рис", 1, "г"), new List<Recipe>()) })).Name);
}
