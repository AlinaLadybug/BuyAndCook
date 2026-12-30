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

public sealed class CalendarPageTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"calendar-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _app;

    public CalendarPageTests() => _app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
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

    private static async Task<HttpClient> SignedInAsync(WebApplicationFactory<Program> app)
    {
        var client = app.CreateClient();
        var form = await client.GetStringAsync("/login");
        await client.PostAsync("/account/register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["email"] = "a@example.com",
            ["password"] = "Test-password-1",
            ["returnUrl"] = "/",
            ["__RequestVerificationToken"] = Regex.Match(form, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value
        }));
        return client;
    }

    private static async Task<string> PageAsync(HttpClient client, string url) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(url));

    private static string Range(string html) => Regex.Match(html, "<p class=\"ui-range\">(.*?)</p>").Groups[1].Value;

    [Fact]
    public async Task An_empty_week_links_to_the_ready_menus()
    {
        var client = await SignedInAsync(_app);

        Assert.Contains("href=\"/menus\"", await PageAsync(client, "/calendar"));
    }

    [Fact]
    public async Task The_address_chooses_the_week()
    {
        var client = await SignedInAsync(_app);

        var html = await PageAsync(client, "/calendar?week=2027-01-03");

        Assert.Equal("28 грудня 2026 – 3 січня 2027", Range(html));
        Assert.Contains("href=\"/calendar?week=2026-12-21\"", html);
        Assert.Contains("href=\"/calendar?week=2027-01-04\"", html);
        Assert.Equal(21, Regex.Matches(html, "aria-label=\"Додати: ").Count);
        Assert.Contains("aria-label=\"Додати: вечеря, неділя 3 січня\"", html);
    }

    [Fact]
    public async Task The_range_names_the_year_only_outside_the_current_one()
    {
        var client = await SignedInAsync(_app);
        var year = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, "Europe/Kyiv").Year;

        Assert.DoesNotContain($"{year}", Range(await PageAsync(client, $"/calendar?week={year}-06-15")));
        Assert.Matches($"{year - 1}.*{year - 1}", Range(await PageAsync(client, $"/calendar?week={year - 1}-06-15")));
    }

    [Theory]
    [InlineData("?week=nonsense")]
    [InlineData("?week=2026-13-40")]
    [InlineData("?week=0001-01-01")]
    [InlineData("?week=9999-12-31")]
    public async Task An_unusable_week_shows_the_current_one(string query)
    {
        var client = await SignedInAsync(_app);
        var current = Range(await PageAsync(client, "/calendar"));

        Assert.NotEmpty(current);
        Assert.Equal(current, Range(await PageAsync(client, "/calendar" + query)));
    }

    [Fact]
    public async Task A_load_failure_is_not_an_empty_week()
    {
        using var app = _app.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IRecipeProvider, BrokenRecipes>()));

        var html = await PageAsync(await SignedInAsync(app), "/calendar");

        Assert.Matches("role=\"alert\"[^>]*>Не вдалося завантажити календар", html);
        Assert.Contains("Спробувати ще", html);
        Assert.DoesNotContain("Тиждень поки порожній", html);
        Assert.DoesNotContain("Сніданок", html);
    }

    private sealed class BrokenRecipes : IRecipeProvider
    {
        public Task<IReadOnlyList<Recipe>> GetRecipesAsync() => throw new InvalidOperationException("broken");
    }
}
