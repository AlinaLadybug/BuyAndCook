using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Services;

namespace BuyAndCook.Web.Tests;

public sealed class SearchTextFilterTests
{
    private static Recipe Dish(string name, string ingredient = "Вигаданий продукт", string? author = null) => new()
    {
        Name = name,
        Author = author,
        Ingredients = { new Ingredient { Name = ingredient } }
    };

    [Theory]
    [InlineData("'")]
    [InlineData("’")]
    [InlineData("ʼ")]
    [InlineData("`")]
    public void Every_apostrophe_is_the_same_sign(string typed)
    {
        foreach (var written in new[] { "'", "’", "ʼ", "`" })
        {
            Assert.True(RecipeSearch.Matches(Dish($"М{written}ясо з печі"), $"м{typed}ясо", null));
            Assert.True(RecipeSearch.Matches(Dish("Вигадана страва", $"М{written}ясо"), $"м{typed}ясо", null));
        }
    }

    [Theory]
    [InlineData("Вигаданий Кухар", null, true)]
    [InlineData("Вигаданий Кухар", "Вигаданий Кухар", true)]
    [InlineData("Вигаданий Кухар", "вигаданий кухар", true)]
    [InlineData("Дар’я", "Дар'я", true)]
    [InlineData("Вигаданий Кухар", "Вигаданий", false)]
    [InlineData(null, "Вигаданий Кухар", false)]
    public void The_author_is_the_whole_name(string? written, string? wanted, bool passes) =>
        Assert.Equal(passes, RecipeSearch.Matches(Dish("Вигадана страва", author: written), "", null, wanted));

    [Theory]
    [InlineData("страва", true)]
    [InlineData("ананас", false)]
    public void The_author_combines_with_the_search(string query, bool passes) =>
        Assert.Equal(passes, RecipeSearch.Matches(Dish("Вигадана страва", author: "Вигаданий Кухар"), query, null, "Вигаданий Кухар"));
}
