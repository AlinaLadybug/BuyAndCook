using System.Text;
using BuyAndCook.Application.Abstractions;
using BuyAndCook.Domain.Models;
using BuyAndCook.Infrastructure.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BuyAndCook.Web.Tests;

public sealed class MenuDataTests
{
    private const string Recipes = """[{"id":"a","name":"Таємна страва"},{"id":"b","name":"Друга"}]""";

    private sealed class Source(string json) : IRecipeDataSource
    {
        public int Opened { get; private set; }

        public string Json { get; set; } = json;

        // Set to hold the stream back until the test completes it.
        public Task Gate { get; set; } = Task.CompletedTask;

        public async Task<Stream> OpenStreamAsync()
        {
            Opened++;
            await Gate;
            return new MemoryStream(Encoding.UTF8.GetBytes(Json));
        }
    }

    private sealed class Log : ILogger<RecipeDataService>
    {
        public List<string> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        void ILogger.Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format) =>
            Lines.Add(format(state, exception));
    }

    private static string Dish(object day, string meal, string recipe) =>
        $$"""{"day":{{day}},"meal":"{{meal}}","recipeId":"{{recipe}}"}""";

    private static string Menu(string id, params string[] dishes) =>
        $$"""{"id":"{{id}}","title":"T","author":"BuyAndCook","topics":["x"],"dishes":[{{string.Join(",", dishes)}}]}""";

    private static async Task<(IReadOnlyList<Recipe> Recipes, IReadOnlyList<Menu> Menus, Log Log)> Load(string menus)
    {
        var log = new Log();
        var service = new RecipeDataService(new Source($$"""{"recipes":{{Recipes}}{{menus}}}"""), log);
        return (await service.GetRecipesAsync(), await service.GetMenusAsync(), log);
    }

    [Theory]
    [InlineData("")]
    [InlineData(""","menus":null""")]
    [InlineData(""","menus":[]""")]
    public async Task No_menus_is_empty(string menus)
    {
        var (recipes, loaded, log) = await Load(menus);

        Assert.Equal(2, recipes.Count);
        Assert.Empty(loaded);
        Assert.Empty(log.Lines);
    }

    [Fact]
    public async Task Reads_menus_in_file_order_and_dishes_by_day_and_meal()
    {
        var second = Menu("second", Dish(7, "breakfast", "a"), Dish(1, "dinner", "b"));
        var (_, menus, log) = await Load($""","menus":[{second},{Menu("first", Dish(2, "dinner", "a"), Dish(2, "lunch", "b"))}]""");

        Assert.Equal(["second", "first"], menus.Select(m => m.Id));
        Assert.Equal(("T", "BuyAndCook", "x"), (menus[0].Title, menus[0].Author, Assert.Single(menus[0].Topics)));
        Assert.Equal([(1, "dinner", "b"), (7, "breakfast", "a")], menus[0].Dishes.Select(d => (d.Day, d.Meal, d.RecipeId)));
        Assert.Equal(["lunch", "dinner"], menus[1].Dishes.Select(d => d.Meal));
        Assert.All(menus.SelectMany(m => m.Dishes), d => Assert.True(d.Available));
        Assert.Empty(log.Lines);
    }

    [Theory]
    [InlineData("""{"day":0,"meal":"lunch","recipeId":"b"}""")]
    [InlineData("""{"day":8,"meal":"lunch","recipeId":"b"}""")]
    [InlineData("""{"day":1.5,"meal":"lunch","recipeId":"b"}""")]
    [InlineData("""{"day":"1","meal":"lunch","recipeId":"b"}""")]
    [InlineData("""{"meal":"lunch","recipeId":"b"}""")]
    [InlineData("""{"day":1,"meal":"supper","recipeId":"b"}""")]
    [InlineData("""{"day":1,"meal":"lunch","recipeId":5}""")]
    [InlineData("""{"day":1,"meal":"lunch","recipeId":"\ud800"}""")]
    [InlineData("""{"day":2,"meal":"dinner","recipeId":"a"}""")]
    [InlineData("7")]
    public async Task Leaves_out_a_bad_dish(string bad)
    {
        var (recipes, menus, log) = await Load($""","menus":[{Menu("m", Dish(1, "lunch", "a"), bad)},{Menu("n")}]""");

        Assert.Equal(2, recipes.Count);
        Assert.Equal(["m", "n"], menus.Select(m => m.Id));
        Assert.Equal("a", Assert.Single(menus[0].Dishes).RecipeId);
        Assert.StartsWith("Menu m:", Assert.Single(log.Lines));
    }

    [Theory]
    [InlineData("7")]
    [InlineData("""{"title":"T","dishes":[]}""")]
    [InlineData("""{"id":"x","dishes":[]}""")]
    [InlineData("""{"id":"x","title":"T","dishes":{}}""")]
    [InlineData("""{"id":"m","title":"T","dishes":[]}""")]
    public async Task Leaves_out_a_bad_menu(string bad)
    {
        var (recipes, menus, log) = await Load($""","menus":[{Menu("m")},{bad}]""");

        Assert.Equal(2, recipes.Count);
        Assert.Equal("m", Assert.Single(menus).Id);
        Assert.Single(log.Lines);
    }

    [Theory]
    [InlineData("family/week")]
    [InlineData("..")]
    [InlineData("Home")]
    [InlineData("home week")]
    [InlineData("тиждень")]
    [InlineData("-week")]
    [InlineData("week-")]
    [InlineData("home--week")]
    [InlineData("week\\n")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 61
    public async Task Leaves_out_a_menu_with_a_bad_id(string bad)
    {
        var (_, menus, log) = await Load($""","menus":[{Menu(bad)},{Menu("home-week-2")},{Menu(new string('a', 60))}]""");

        Assert.Equal(["home-week-2", new string('a', 60)], menus.Select(m => m.Id));
        Assert.Contains("number 1", Assert.Single(log.Lines));
    }

    [Theory]
    [InlineData("\"week\"")]
    [InlineData("5")]
    [InlineData("""{"id":"m"}""")]
    public async Task Menus_of_a_wrong_type_keep_the_recipes(string value)
    {
        var (recipes, menus, log) = await Load($""","menus":{value}""");

        Assert.Equal(2, recipes.Count);
        Assert.Empty(menus);
        Assert.Single(log.Lines);
    }

    [Fact]
    public async Task Keeps_a_dish_without_a_recipe_as_unavailable_and_logs_no_recipe_content()
    {
        var (_, menus, log) = await Load($""","menus":[{Menu("m", Dish(1, "lunch", "a"), Dish(2, "lunch", "gone"))}]""");

        Assert.Equal([true, false], menus[0].Dishes.Select(d => d.Available));
        var line = Assert.Single(log.Lines);
        Assert.Contains("m", line);
        Assert.DoesNotContain("gone", line);
        Assert.DoesNotContain("Таємна", line);
    }

    [Fact]
    public async Task A_null_recipe_entry_does_not_stop_the_load()
    {
        var service = new RecipeDataService(new Source($$"""{"recipes":[null,{"id":"a"}],"menus":[{{Menu("m", Dish(1, "lunch", "a"))}}]}"""));

        Assert.Equal(2, (await service.GetRecipesAsync()).Count);
        Assert.True(Assert.Single((await service.GetMenusAsync())[0].Dishes).Available);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"menus":[]}""")]
    [InlineData("""{"recipes":null}""")]
    [InlineData("null")]
    public async Task A_file_without_recipes_cannot_be_read(string json)
    {
        var service = new RecipeDataService(new Source(json));

        await Assert.ThrowsAsync<InvalidDataException>(service.GetRecipesAsync);
        await Assert.ThrowsAsync<InvalidDataException>(service.GetMenusAsync);
    }

    [Fact]
    public async Task An_empty_list_of_recipes_is_an_empty_catalogue()
    {
        var service = new RecipeDataService(new Source("""{"recipes":[]}"""));

        Assert.Empty(await service.GetRecipesAsync());
        Assert.Empty(await service.GetMenusAsync());
    }

    [Fact]
    public async Task A_repaired_file_is_read_by_the_next_call()
    {
        var source = new Source("{}");
        var service = new RecipeDataService(source);
        await Assert.ThrowsAsync<InvalidDataException>(service.GetRecipesAsync);

        source.Json = $$"""{"recipes":{{Recipes}}}""";

        Assert.Equal(2, (await service.GetRecipesAsync()).Count);
    }

    [Fact]
    public async Task Loads_the_file_once_for_recipes_and_menus()
    {
        var source = new Source($$"""{"recipes":{{Recipes}}}""");
        var gate = new TaskCompletionSource();
        source.Gate = gate.Task;
        var service = new RecipeDataService(source);

        // All three calls are made while the first load still waits for its stream.
        Task[] calls = [service.GetRecipesAsync(), service.GetMenusAsync(), service.GetRecipesAsync()];
        gate.SetResult();
        await Task.WhenAll(calls);

        Assert.Equal(1, source.Opened);
    }

    [Fact]
    public async Task The_app_serves_the_sample_menus_from_the_same_service()
    {
        var path = Path.Combine(Path.GetTempPath(), $"menus-{Guid.NewGuid():N}.db");
        using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Database:Path", path);
            builder.UseSetting("SilpoMcp:UseStub", "true");
        });
        var provider = app.Services.GetRequiredService<IMenuProvider>();

        var menus = await provider.GetMenusAsync();

        Assert.Same(app.Services.GetRequiredService<IRecipeProvider>(), provider);
        Assert.Equal(2, menus.Count);
        Assert.All(menus.SelectMany(m => m.Dishes), d => Assert.True(d.Available));
    }
}
