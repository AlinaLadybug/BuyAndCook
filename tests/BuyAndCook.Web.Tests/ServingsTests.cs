using System.Text.Json;
using BuyAndCook.Application.Abstractions;
using BuyAndCook.Application.Services;
using BuyAndCook.Domain.Models;
using BuyAndCook.Infrastructure.Services;
using BuyAndCook.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace BuyAndCook.Web.Tests;

public sealed class ServingsTests
{
    private static string Text(double quantity, string unit, int written, int chosen)
    {
        var (mark, item) = ServingsScale.Scale(new Ingredient("Щось", quantity, unit), written, chosen);
        return mark + RecipeText.Amount(item);
    }

    [Theory]
    // Halves.
    [InlineData(1, "шт", 2, 1, "0,5 шт")]
    [InlineData(0.5, "ч. л.", 4, 2, "0,25 ч. л.")]
    [InlineData(1.5, "ст. л.", 2, 4, "3 ст. л.")]
    // Thirds: a shortened number is marked.
    [InlineData(1, "шт", 3, 1, "≈0,33 шт")]
    [InlineData(2, "л", 3, 1, "≈0,67 л")]
    [InlineData(100, "г", 3, 3, "100 г")]
    [InlineData(100, "г", 3, 1, "≈33,33 г")]
    [InlineData(0.333, "ч. л.", 3, 6, "≈0,67 ч. л.")]
    // The unit stays, however large or small the number.
    [InlineData(800, "г", 4, 20, "4 000 г")]
    [InlineData(1.2, "кг", 4, 1, "0,3 кг")]
    [InlineData(0.25, "ч. л.", 100, 1, "менше 0,01 ч. л.")]
    // Counted units take the form of the new number.
    [InlineData(1, "зубчик", 2, 4, "2 зубчики")]
    [InlineData(2, "зубчики", 2, 5, "5 зубчиків")]
    [InlineData(2, "зубчики", 4, 2, "1 зубчик")]
    [InlineData(1, "пучок", 2, 3, "1,5 пучка")]
    [InlineData(2, "головка", 4, 3, "1,5 головки")]
    // Without a number there is nothing to recalculate.
    [InlineData(0, "за смаком", 2, 7, "за смаком")]
    public void Scales_and_rounds(double quantity, string unit, int written, int chosen, string expected) =>
        // The culture separates thousands with a no-break space.
        Assert.Equal(expected, Text(quantity, unit, written, chosen).Replace('\u00a0', ' '));

    [Fact]
    public void The_written_number_of_servings_changes_no_text()
    {
        var head = new Ingredient("Капуста", 2, "головка");

        Assert.Same(head, ServingsScale.Scale(head, 4, 4).Item);
        Assert.Same(head, ServingsScale.Scale(head, 0, 0).Item);
    }

    [Fact]
    public void Scaling_up_and_back_starts_from_the_original()
    {
        var oil = new Ingredient("Олія", 1, "ст. л.");

        Assert.Equal("≈6,67 ст. л.", Text(1, "ст. л.", 3, 20));
        Assert.Equal("1 ст. л.", RecipeText.Amount(ServingsScale.Scale(oil, 3, 3).Item));
        Assert.Equal((1, "ст. л."), (oil.Quantity, oil.Unit));
    }

    [Fact]
    public async Task Missing_servings_and_time_stay_unknown()
    {
        var recipes = await new RecipeDataService(new Source()).GetRecipesAsync();

        Assert.Equal((4, 45), (recipes[0].Servings, recipes[0].TotalMinutes));
        Assert.Equal(((int?)null, (int?)null), (recipes[1].Servings, recipes[1].TotalMinutes));
    }

    private sealed class Source : IRecipeDataSource
    {
        public Task<Stream> OpenStreamAsync() => Task.FromResult<Stream>(new MemoryStream(
            """{ "recipes": [ { "id": "a", "servings": 4, "totalMinutes": 45 }, { "id": "b" } ] }"""u8.ToArray()));
    }

    [Fact]
    public async Task The_api_tells_servings_and_time_to_a_guest()
    {
        var path = Path.Combine(Path.GetTempPath(), $"servings-{Guid.NewGuid():N}.db");
        using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Database:Path", path);
            builder.UseSetting("SilpoMcp:UseStub", "true");
        });
        var client = app.CreateClient();
        async Task<JsonElement> Get(string id) => JsonDocument.Parse(await client.GetStringAsync($"/api/recipes/{id}")).RootElement;

        var mlynci = await Get("mlynci-milk");
        var borscht = await Get("borscht-ua");

        Assert.Equal(6, mlynci.GetProperty("servings").GetInt32());
        Assert.Equal(90, mlynci.GetProperty("totalMinutes").GetInt32());
        Assert.Equal(JsonValueKind.Null, borscht.GetProperty("servings").ValueKind);
        Assert.Equal(JsonValueKind.Null, borscht.GetProperty("totalMinutes").ValueKind);
        SqliteConnection.ClearAllPools();
        File.Delete(path);
    }
}
