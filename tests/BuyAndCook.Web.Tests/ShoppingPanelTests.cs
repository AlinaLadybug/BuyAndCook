using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace BuyAndCook.Web.Tests;

/// <summary>States of the list panel that the sample recipes cannot produce.</summary>
public sealed class ShoppingPanelTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"panel-{Guid.NewGuid():N}.db");
    private readonly string _recipes = Path.Combine(Path.GetTempPath(), $"panel-{Guid.NewGuid():N}.json");
    private readonly WebApplicationFactory<Program> _app;

    public ShoppingPanelTests()
    {
        File.WriteAllText(_recipes, """{"recipes":[{"id":"water","name":"Ніщо","ingredients":[],"steps":[]}]}""");
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Database:Path", _path);
            builder.UseSetting("Recipes:Path", _recipes);
            builder.UseSetting("SilpoMcp:UseStub", "true");
            builder.UseSetting("MetroApi:Enabled", "true");
        });
    }

    public void Dispose()
    {
        _app.Dispose();
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
        File.Delete(_recipes);
    }

    // Registers and adds the recipe on the way in.
    private async Task<HttpClient> CookAsync()
    {
        var client = _app.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var page = await client.GetStringAsync("/login");
        var response = await client.PostAsync("/account/register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["email"] = "cook@example.com",
            ["password"] = "Test-password-1",
            ["returnUrl"] = "/",
            ["add"] = "water",
            ["__RequestVerificationToken"] = Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value
        }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    // Only the list dialog: the page has alerts of its own.
    private static async Task<string> ListPanelAsync(HttpClient client) => Regex.Match(
        WebUtility.HtmlDecode(await client.GetStringAsync("/")),
        "<dialog[^>]*aria-labelledby=\"ui-list-title\".*?</dialog>", RegexOptions.Singleline).Value;

    [Fact]
    public async Task A_recipe_without_ingredients_says_so()
    {
        var html = await ListPanelAsync(await CookAsync());

        Assert.Contains("data-testid=\"plan-dishes\"", html);
        Assert.Contains("Для вибраних страв не вказано інгредієнтів.", html);
        Assert.DoesNotContain("data-testid=\"shopping-list\"", html);
        Assert.Contains("data-testid=\"metro-card\"", html);
    }

    [Theory]
    [InlineData("PlanItems")]
    [InlineData("ListDays")]
    public async Task A_list_that_did_not_load_is_not_shown_as_empty_or_shorter(string table)
    {
        var client = await CookAsync();
        await using (var db = new SqliteConnection($"Data Source={_path}"))
        {
            await db.OpenAsync();
            var drop = db.CreateCommand();
            drop.CommandText = $"DROP TABLE {table}";
            await drop.ExecuteNonQueryAsync();
        }

        var html = await ListPanelAsync(client);

        Assert.Contains("Не вдалося завантажити план.", html);
        Assert.DoesNotContain("Додай страву, і ми складемо список.", html);
        Assert.DoesNotContain("data-testid=\"plan-dishes\"", html);
        Assert.DoesNotContain("Metro", html);
    }
}
