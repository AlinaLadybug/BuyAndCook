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

public sealed class MenuPageTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"menus-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _app;

    public MenuPageTests() => _app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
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

    private sealed class Menus(Func<IReadOnlyList<Menu>> read) : IMenuProvider
    {
        public Task<IReadOnlyList<Menu>> GetMenusAsync() => Task.FromResult(read());
    }

    private WebApplicationFactory<Program> With(Func<IReadOnlyList<Menu>> read) => _app.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services => services.AddSingleton<IMenuProvider>(new Menus(read))));

    private static readonly Func<IReadOnlyList<Menu>> Broken = () => throw new InvalidOperationException("broken");

    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(WebApplicationFactory<Program> app, string url)
    {
        var response = await app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }).GetAsync(url);
        return (response.StatusCode, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }

    private static async Task<string> PageAsync(WebApplicationFactory<Program> app, string url)
    {
        var (status, html) = await GetAsync(app, url);
        Assert.Equal(HttpStatusCode.OK, status);
        return html;
    }

    private static List<string> Titles(string html) =>
        Regex.Matches(html, "<h2[^>]*><a href=\"/menus/[^\"]*\"[^>]*>(.*?)</a></h2>").Select(m => m.Groups[1].Value).ToList();

    [Theory]
    [InlineData("", "Домашній тиждень|Смачні вихідні")]
    [InlineData("ДОМАШНІЙ", "Домашній тиждень")] // title
    [InlineData("  випічка ", "Смачні вихідні")] // topic
    [InlineData("УКРАЇНСЬКА КУХНЯ", "Домашній тиждень")]
    [InlineData("buyandcook", "Домашній тиждень|Смачні вихідні")] // author
    [InlineData("БОРЩ", "Домашній тиждень")] // dish name
    [InlineData("сирник", "Домашній тиждень|Смачні вихідні")]
    public async Task A_search_finds_menus(string query, string titles)
    {
        var html = await PageAsync(_app, $"/menus?q={Uri.EscapeDataString(query)}");

        var expected = titles.Split('|');
        Assert.Equal(expected, Titles(html));
        Assert.Contains($"Знайдено {expected.Length} меню", html);
        Assert.Single(Regex.Matches(html, "<h1[ >]"));
    }

    [Fact]
    public async Task A_plus_in_the_form_address_is_a_space()
    {
        var html = await PageAsync(_app, $"/menus?q={Uri.EscapeDataString("смачні")}+{Uri.EscapeDataString("вихідні")}");

        Assert.Equal(["Смачні вихідні"], Titles(html));
    }

    [Theory]
    [InlineData("'")]
    [InlineData("’")]
    [InlineData("ʼ")]
    [InlineData("`")]
    public async Task Every_apostrophe_finds_every_other(string typed)
    {
        using var app = With(() => new[] { "'", "’", "ʼ", "`" }
            .Select((mark, i) => new Menu { Id = $"m{i}", Title = $"П{mark}ятниця" }).ToList());

        var html = await PageAsync(app, $"/menus?q={Uri.EscapeDataString($"п{typed}ят")}");

        Assert.Equal(4, Titles(html).Count);
    }

    [Fact]
    public async Task A_long_query_is_cut_for_the_search_and_the_sign_in()
    {
        var html = await PageAsync(_app, $"/menus?q={Uri.EscapeDataString(new string('б', 1000))}");

        var cut = new string('б', 200);
        Assert.Matches("<input[^>]*maxlength=\"200\"", html);
        Assert.Contains($"value=\"{cut}\"", html);
        Assert.Contains($"«{cut}»", html);
        var back = Uri.EscapeDataString($"/menus?q={Uri.EscapeDataString(cut)}");
        Assert.Contains($"href=\"/login?returnUrl={back}\"", html);
    }

    [Fact]
    public async Task The_placeholder_letter_keeps_an_emoji_whole()
    {
        using var app = With(() => [new Menu { Id = "m", Title = "👨‍👩‍👧 Родина" }]);

        Assert.Matches("<span class=\"ui-letter\"[^>]*>👨‍👩‍👧</span>", await PageAsync(app, "/menus"));
    }

    [Fact]
    public async Task No_match_offers_to_clear_the_search()
    {
        var html = await PageAsync(_app, $"/menus?q={Uri.EscapeDataString("ананас")}");

        Assert.Empty(Titles(html));
        Assert.Contains("Нічого не знайшли за запитом «ананас»", html);
        Assert.Matches("<a[^>]*href=\"/menus\"[^>]*>Очистити пошук</a>", html);
        Assert.DoesNotContain("Знайдено", html);
    }

    [Fact]
    public async Task A_menu_without_dishes_shows_a_letter_and_no_menus_is_said_so()
    {
        using var bare = With(() => [new Menu { Id = "bare", Title = "Порожнє" }]);
        var card = await PageAsync(bare, "/menus");
        Assert.Contains("0 страв", card);
        Assert.Matches("<span class=\"ui-letter\"[^>]*>П</span>", card);

        using var none = With(() => []);
        var empty = await PageAsync(none, "/menus");
        Assert.Contains("Готових меню поки немає.", empty);
        Assert.DoesNotContain("role=\"search\"", empty);
    }

    [Fact]
    public async Task A_failed_read_offers_to_try_again()
    {
        using var app = With(Broken);

        foreach (var url in new[] { "/menus?q=abc", "/menus/home-week" })
        {
            var html = await PageAsync(app, url);
            Assert.Matches("role=\"alert\"[^>]*>Не вдалося завантажити меню.", html);
            Assert.Matches($"<a[^>]*href=\"{Regex.Escape(url)}\"[^>]*>Спробувати ще</a>", html);
            Assert.Single(Regex.Matches(html, "<h1[ >]"));
        }
    }

    [Fact]
    public async Task A_menu_shows_the_week_and_links_the_recipes()
    {
        var html = await PageAsync(_app, "/menus/home-week");

        Assert.Equal(["Понеділок", "Вівторок", "Середа", "Четвер", "П’ятниця", "Субота", "Неділя"],
            Regex.Matches(html, "<h2[^>]*>(.*?)</h2>").Select(m => m.Groups[1].Value));
        Assert.Contains("Автор: BuyAndCook", html);
        Assert.Contains("Українська кухня, Для родини", html);
        Assert.Contains("href=\"/?recipe=borscht-ua\"", html);
        // Friday is the only day with nothing; the six others show all three meals.
        Assert.Single(Regex.Matches(html, "На цей день страв немає."));
        Assert.Equal(18, Regex.Matches(html, "<h3[^>]*>(Сніданок|Обід|Вечеря)</h3>").Count);
        Assert.Equal(12, Regex.Matches(html, ">Порожньо<").Count);
    }

    [Fact]
    public async Task A_missing_recipe_has_no_link()
    {
        using var app = With(() =>
        [
            new Menu { Id = "m-1", Title = "Т", Dishes = [new MenuDish { Day = 1, Meal = "lunch", RecipeId = "gone" }] }
        ]);

        Assert.Contains("href=\"/menus/m-1\"", await PageAsync(app, "/menus"));
        var html = await PageAsync(app, "/menus/m-1");

        Assert.Contains("Рецепт недоступний", html);
        Assert.DoesNotContain("/?recipe=", html);
    }

    [Fact]
    public async Task An_unknown_menu_is_a_404()
    {
        var (status, html) = await GetAsync(_app, "/menus/no-such-menu");

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Contains("Такої сторінки немає", html);
    }

    [Fact]
    public async Task Home_links_to_the_menus_only_when_there_are_some()
    {
        const string link = "href=\"/menus\"";
        Assert.Contains(link, await PageAsync(_app, "/"));

        foreach (var read in new[] { Broken, () => [] })
        {
            using var app = With(read);
            var html = await PageAsync(app, "/");
            Assert.DoesNotContain(link, html);
            Assert.Contains("ui-card-name", html);
        }
    }

    [Theory]
    [InlineData("/menus", true)]
    [InlineData("/menus?q=%D0%B1&x=../", true)]
    [InlineData("/menus/home-week", true)]
    [InlineData("/menus/", true)]
    [InlineData("/MENUS", true)]
    [InlineData("/Menus/home-week/?x=1", true)]
    [InlineData("/menus/home-week/", true)]
    [InlineData("/menus//", false)]
    [InlineData("/menus/home-week//", false)]
    [InlineData("/menus/./", false)]
    [InlineData("/menus/../", false)]
    [InlineData("/menus/..", false)]
    [InlineData("/menus/%2e%2E", false)]
    [InlineData("/menus/../calendar", false)]
    [InlineData("/menus/x%2F..", false)]
    [InlineData("/menus/a/b", false)]
    [InlineData("/menus\\..\\calendar", false)]
    [InlineData("/menus/x\\y", false)]
    [InlineData("/menusx", false)]
    [InlineData("//evil.example/menus", false)]
    [InlineData("https://evil.example/menus", false)]
    public async Task Browsing_without_signing_in_returns_only_to_menu_pages(string returnUrl, bool kept)
    {
        var html = await PageAsync(_app, $"/login?returnUrl={Uri.EscapeDataString(returnUrl)}");

        var href = Regex.Match(html, "<a class=\"ui-link\" href=\"([^\"]*)\" target=\"_top\">Переглянути рецепти без входу</a>").Groups[1].Value;
        Assert.Equal(kept ? returnUrl : "/", href);
    }
}
