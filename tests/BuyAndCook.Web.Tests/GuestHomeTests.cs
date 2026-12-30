using System.Net;
using BuyAndCook.Application.Abstractions;
using BuyAndCook.Domain.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace BuyAndCook.Web.Tests;

public sealed class GuestHomeTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"guest-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _app;

    public GuestHomeTests() => _app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database:Path", _path);
        builder.UseSetting("SilpoMcp:UseStub", "true");
    });

    public void Dispose()
    {
        _app.Dispose();
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private static async Task<string> HomeAsync(WebApplicationFactory<Program> app)
    {
        var response = await app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }).GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_guest_gets_the_recipes()
    {
        var html = await HomeAsync(_app);

        Assert.Contains("Увійти", html);
        Assert.DoesNotContain("Вийти", html);
        var recipes = await _app.Services.GetRequiredService<IRecipeProvider>().GetRecipesAsync();
        Assert.NotEmpty(recipes);
        Assert.All(recipes, recipe => Assert.Contains(recipe.Name, html));
    }

    [Fact]
    public async Task A_recipe_failure_keeps_the_page_and_navigation()
    {
        using var app = _app.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IRecipeProvider, BrokenRecipes>()));

        var html = await HomeAsync(app);

        Assert.Contains("Не вдалося завантажити рецепти", html);
        Assert.Contains("aria-label=\"Розділи\"", html);
        Assert.Contains("Увійти", html);
    }

    private sealed class BrokenRecipes : IRecipeProvider
    {
        public Task<IReadOnlyList<Recipe>> GetRecipesAsync() => throw new InvalidOperationException("broken");
    }
}
