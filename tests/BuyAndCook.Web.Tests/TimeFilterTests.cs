using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Services;

namespace BuyAndCook.Web.Tests;

public sealed class TimeFilterTests
{
    private static Recipe Dish(int? minutes) => new()
    {
        Name = "Вигадана страва",
        TotalMinutes = minutes,
        Ingredients = { new Ingredient { Name = "Вигаданий продукт" } }
    };

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(null, 120, false)]
    [InlineData(0, 30, false)]
    [InlineData(29, 30, true)]
    [InlineData(30, 30, true)]
    [InlineData(31, 30, false)]
    [InlineData(120, 120, true)]
    public void A_limit_keeps_only_stated_times_within_it(int? minutes, int? limit, bool passes) =>
        Assert.Equal(passes, RecipeSearch.Matches(Dish(minutes), "", limit));

    [Theory]
    [InlineData("страва", 30, true)]
    [InlineData(" продукт ", 30, true)]
    [InlineData("ананас", 30, false)]
    [InlineData("страва", 15, false)]
    public void The_limit_combines_with_the_search(string query, int limit, bool passes) =>
        Assert.Equal(passes, RecipeSearch.Matches(Dish(20), query, limit));
}
