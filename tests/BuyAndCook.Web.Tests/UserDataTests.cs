using BuyAndCook.Application.Services;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Data;
using BuyAndCook.Web.Silpo;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Npgsql;

namespace BuyAndCook.Web.Tests;

public sealed class UserDataTests : IDisposable
{
    private readonly TestDatabase _database = new();
    private readonly UserStore _store;

    public UserDataTests()
    {
        _store = new UserStore(_database);
        using var db = _database.CreateDbContext();
        db.Users.AddRange(new IdentityUser { Id = "a" }, new IdentityUser { Id = "b" });
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task Each_user_has_their_own_plan()
    {
        await _store.AddToPlanAsync("a", "plov");
        await _store.AddToPlanAsync("a", "plov");
        await _store.AddToPlanAsync("b", "borscht");
        await _store.RemoveFromPlanAsync("b", "plov");

        Assert.Equal(new[] { "plov" }, await _store.GetPlanAsync("a"));
        Assert.Equal(new[] { "borscht" }, await _store.GetPlanAsync("b"));
    }

    [Fact]
    public async Task Each_user_has_their_own_search_words()
    {
        await _store.SaveSearchWordAsync("a", "silpo", "Рис", "рис довгий");
        await _store.SaveSearchWordAsync("a", "silpo", "Рис", "рис басматі");
        await _store.SaveSearchWordAsync("b", "silpo", "Рис", "рис круглий");

        Assert.Equal("рис басматі", (await _store.GetSearchWordsAsync("a", "silpo"))["Рис"]);
        Assert.Equal("рис круглий", (await _store.GetSearchWordsAsync("b", "silpo"))["Рис"]);
    }

    [Fact]
    public void Each_user_has_their_own_silpo_connection()
    {
        var tokens = new SilpoTokenStore(_database, new EphemeralDataProtectionProvider());
        tokens.SaveTokens("a", new SilpoTokens("client", "access", null, DateTimeOffset.UtcNow));

        Assert.NotNull(tokens.GetTokens("a"));
        Assert.Null(tokens.GetTokens("b"));
    }

    [Fact]
    public void An_unknown_amount_is_merged_into_a_known_one()
    {
        var list = new ShoppingListGenerator().GenerateShoppingList(new[]
        {
            new Recipe("a", new() { new("Сіль", 1, "ч. л."), new("Перець", 0, "за смаком") }),
            new Recipe("b", new() { new("сіль", 0, "за смаком"), new("Сіль морська", 0, "щіпка") })
        });

        Assert.Equal(new[] { "1 ч. л. Сіль", "за смаком Перець", "щіпка Сіль морська" }, list.Select(item => item.ToString()));
        // "Сіль морська" shares the store rule with "Сіль": still one product line.
        var salt = Assert.Single(IngredientNeeds.Build(list), need => need.Name == "Сіль");
        Assert.Equal("1 ч. л.", salt.AmountText);
    }

    [Fact]
    public void A_provider_uri_becomes_a_connection_string()
    {
        var parsed = new NpgsqlConnectionStringBuilder(DatabaseSetup.FromUri(
            "postgresql://owner:p%40ss@host.example/buyandcook?sslmode=require&channel_binding=require"));

        Assert.Equal(("host.example", 5432, "buyandcook"), (parsed.Host, parsed.Port, parsed.Database));
        Assert.Equal(("owner", "p@ss"), (parsed.Username, parsed.Password));
        Assert.Equal((SslMode.Require, ChannelBinding.Require), (parsed.SslMode, parsed.ChannelBinding));
        Assert.Equal("Host=db", DatabaseSetup.FromUri("Host=db"));
    }
}
