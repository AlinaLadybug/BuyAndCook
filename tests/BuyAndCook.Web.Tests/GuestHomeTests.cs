using System.Net;
using System.Text.RegularExpressions;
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

    private static async Task<string> HomeAsync(WebApplicationFactory<Program> app, string url = "/")
    {
        var response = await app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }).GetAsync(url);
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
    public async Task A_guest_cannot_download_the_dataset()
    {
        var response = await _app.CreateClient().GetAsync("/data/recipes.json");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("\"steps\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_search_address_renders_only_matching_recipes()
    {
        var html = await HomeAsync(_app, $"/?q={Uri.EscapeDataString("фета")}");

        var recipes = await _app.Services.GetRequiredService<IRecipeProvider>().GetRecipesAsync();
        var matching = recipes.Where(r => r.Name.Contains("фета", StringComparison.OrdinalIgnoreCase)
            || r.Ingredients.Any(i => i.Name.Contains("фета", StringComparison.OrdinalIgnoreCase))).Select(r => r.Name).ToList();
        Assert.NotEmpty(matching);
        Assert.True(matching.Count < recipes.Count);
        Assert.Equal(matching, Regex.Matches(html, "<span class=\"ui-card-name\"[^>]*>(.*?)</span>").Select(m => m.Groups[1].Value));
        Assert.DoesNotContain("data-testid=\"hero\"", html);
    }

    [Fact]
    public async Task A_recipe_failure_keeps_the_page_and_navigation()
    {
        using var app = _app.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IRecipeProvider, BrokenRecipes>()));

        var html = await HomeAsync(app);

        Assert.Matches("role=\"alert\"[^>]*>Не вдалося завантажити рецепти", html);
        Assert.Contains("aria-label=\"Розділи\"", html);
        Assert.Contains("Увійти", html);

        var search = await HomeAsync(app, $"/?q={Uri.EscapeDataString("борщ")}");

        Assert.Contains("Не вдалося завантажити рецепти", search);
        Assert.Matches("<input[^>]*id=\"ui-search\"[^>]*value=\"борщ\"", search);
        Assert.DoesNotContain("Нічого не знайшли", search);
    }

    [Fact]
    public async Task The_saved_page_sends_a_guest_to_sign_in()
    {
        var response = await _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }).GetAsync("/saved");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.EndsWith("/login?ReturnUrl=%2Fsaved", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task A_failure_on_the_saved_page_is_not_an_empty_collection()
    {
        using var app = _app.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IRecipeProvider, BrokenRecipes>()));
        var client = app.CreateClient();
        var form = await client.GetStringAsync("/login");
        var response = await client.PostAsync("/account/register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["email"] = "a@example.com",
            ["password"] = "Test-password-1",
            ["returnUrl"] = "/saved",
            ["__RequestVerificationToken"] = Regex.Match(form, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value
        }));

        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Matches("role=\"alert\"[^>]*>Не вдалося завантажити збережені рецепти", html);
        Assert.Contains("Спробувати ще", html);
        Assert.DoesNotContain("Тут поки порожньо", html);
    }

    [Fact]
    public async Task A_failure_to_load_the_saved_ids_is_said_and_keeps_the_recipes()
    {
        var client = _app.CreateClient();
        var form = await client.GetStringAsync("/login");
        await client.PostAsync("/account/register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["email"] = "a@example.com",
            ["password"] = "Test-password-1",
            ["returnUrl"] = "/",
            ["__RequestVerificationToken"] = Regex.Match(form, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value
        }));
        await using (var connection = new SqliteConnection($"Data Source={_path}"))
        {
            await connection.OpenAsync();
            var drop = connection.CreateCommand();
            drop.CommandText = "DROP TABLE SavedRecipes";
            await drop.ExecuteNonQueryAsync();
        }

        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/"));

        Assert.Matches("role=\"alert\"[^>]*>Не вдалося завантажити збережені рецепти", html);
        Assert.Contains("data-testid=\"recipe-card\"", html);
        Assert.Contains("Вийти", html);
        Assert.DoesNotMatch("class=\"ui-icon-btn ui-save\"[^>]*aria-pressed", html);
    }

    private sealed class BrokenRecipes : IRecipeProvider
    {
        public Task<IReadOnlyList<Recipe>> GetRecipesAsync() => throw new InvalidOperationException("broken");
    }
}
