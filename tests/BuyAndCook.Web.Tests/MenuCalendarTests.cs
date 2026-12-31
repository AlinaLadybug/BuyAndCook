using System.Net;
using System.Text.RegularExpressions;
using BuyAndCook.Application.Abstractions;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BuyAndCook.Web.Tests;

public sealed class MenuCalendarStoreTests : IDisposable
{
    // A week that crosses the new year.
    private static readonly DateOnly Monday = new(2026, 12, 28);
    private static readonly DateOnly Friday = new(2027, 1, 1);

    private static readonly (DateOnly, Meal, string)[] Menu = [(Monday, Meal.Lunch, "plov"), (Friday, Meal.Dinner, "borscht")];

    private readonly TestDatabase _database = new();
    private readonly UserStore _store;

    public MenuCalendarStoreTests()
    {
        _store = new UserStore(_database);
        using var db = _database.CreateDbContext();
        db.Users.AddRange(new IdentityUser { Id = "a" }, new IdentityUser { Id = "b" });
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    private async Task<IEnumerable<string>> CalendarAsync(string user) =>
        (await _store.GetCalendarAsync(user, Monday, Monday.AddDays(6)))
        .Select(entry => $"{entry.Date:MM-dd} {entry.Meal} {entry.RecipeId} {entry.Servings}");

    [Fact]
    public async Task Adds_across_the_new_year_keeps_what_is_there_and_a_repeat_adds_nothing()
    {
        await _store.SetCalendarEntryAsync("a", Monday, Meal.Lunch, "plov", 7);
        await _store.SetCalendarEntryAsync("a", Friday, Meal.Dinner, "soup", 3);
        await _store.SetCalendarEntryAsync("b", Friday, Meal.Dinner, "borscht", 9);

        var first = await _store.AddDishesAsync("a", Menu, 2, listDays: false);
        var again = await _store.AddDishesAsync("a", Menu, 5, listDays: false);

        Assert.Equal(["borscht"], first.Added.Select(entry => entry.RecipeId));
        Assert.Equal(["plov"], first.AlreadyThere.Select(entry => entry.RecipeId));
        Assert.Empty(again.Added);
        Assert.Equal(2, again.AlreadyThere.Count);
        Assert.Equal(["12-28 Lunch plov 7", "01-01 Dinner borscht 2", "01-01 Dinner soup 3"], await CalendarAsync("a"));
        Assert.Equal(["01-01 Dinner borscht 9"], await CalendarAsync("b"));
        Assert.Empty(await _store.GetListDaysAsync("a"));
    }

    [Fact]
    public async Task Puts_the_days_on_the_list_once_and_only_its_owners()
    {
        await _store.SetCalendarEntryAsync("b", Monday, Meal.Lunch, "plov", 1);
        await _store.AddListDayAsync("b", Monday);
        await _store.SetCalendarEntryAsync("a", Monday, Meal.Breakfast, "soup", 1);
        await _store.AddListDayAsync("a", Monday);

        await _store.AddDishesAsync("a", Menu, 2, listDays: true);
        await _store.AddDishesAsync("a", Menu, 2, listDays: true);

        Assert.Equal([Monday, Friday], await _store.GetListDaysAsync("a"));
        Assert.Equal([Monday], await _store.GetListDaysAsync("b"));
    }

    [Fact]
    public async Task Two_at_once_add_once()
    {
        var dishes = Enumerable.Range(0, 7).Select(i => (Monday.AddDays(i), Meal.Lunch, "plov")).ToList();

        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => _store.AddDishesAsync("a", dishes, 2, listDays: true))));

        Assert.Equal([0, 7], results.Select(result => result.Added.Count).Order());
        Assert.Equal(7, (await CalendarAsync("a")).Count());
        Assert.Equal(7, (await _store.GetListDaysAsync("a")).Count);
    }

    [Fact]
    public async Task A_failure_leaves_nothing()
    {
        using (var db = _database.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER stop BEFORE INSERT ON \"ListDays\" BEGIN SELECT RAISE(ABORT, 'no'); END");
        }

        await Assert.ThrowsAnyAsync<Exception>(() => _store.AddDishesAsync("a", Menu, 2, listDays: true));

        Assert.Empty(await CalendarAsync("a"));
    }
}

public sealed class MenuCalendarPageTests : IDisposable
{
    private const string Step = "/menus/m-1/calendar";
    private const string Add = "/menus/m-1/calendar/add";
    private const string Week = "week=2026-12-30&servings=3";

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"menu-add-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _app;
    private readonly Menus _menus = new();

    public MenuCalendarPageTests() => _app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database:Path", _path);
        builder.UseSetting("SilpoMcp:UseStub", "true");
        builder.ConfigureTestServices(services => services.AddSingleton<IMenuProvider>(_menus));
    });

    public void Dispose()
    {
        _app.Dispose();
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private sealed class Menus : IMenuProvider
    {
        private static MenuDish Dish(int day, string meal, string recipe, bool available = true) =>
            new() { Day = day, Meal = meal, RecipeId = recipe, Available = available };

        public bool Broken { get; set; }

        public Task<IReadOnlyList<Menu>> GetMenusAsync() => Broken ? throw new InvalidDataException("broken") : Task.FromResult<IReadOnlyList<Menu>>(
        [
            new Menu { Id = "m-1", Title = "Т", Dishes = [Dish(1, "lunch", "borscht-ua"), Dish(5, "dinner", "plov-pork"), Dish(7, "lunch", "gone", false)] },
            new Menu { Id = "gone", Title = "Г", Dishes = [Dish(1, "lunch", "gone", false)] }
        ]);
    }

    private HttpClient Client() => _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static string Token(string html) =>
        Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;

    private async Task<HttpClient> SignedInAsync()
    {
        var client = Client();
        var fields = new Dictionary<string, string>
        {
            ["email"] = "menu@example.com",
            ["password"] = "Test-password-1",
            ["__RequestVerificationToken"] = Token(await client.GetStringAsync("/login"))
        };
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/account/register", new FormUrlEncodedContent(fields))).StatusCode);
        return client;
    }

    private static async Task<string> PageAsync(HttpClient client, string url) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(url));

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, string week = "2026-12-30",
        string servings = "3", bool list = false, bool token = true, Dictionary<string, string>? extra = null)
    {
        // The preview showed what the fields say, unless told otherwise.
        var fields = new Dictionary<string, string> { ["week"] = week, ["servings"] = servings, ["shownWeek"] = week, ["shownServings"] = servings };
        foreach (var (name, value) in extra ?? [])
        {
            fields[name] = value;
        }

        if (list)
        {
            fields["list"] = "1";
        }

        if (token)
        {
            fields["__RequestVerificationToken"] = Token(await client.GetStringAsync(Step));
        }

        return await client.PostAsync(url, new FormUrlEncodedContent(fields));
    }

    private List<CalendarEntry> Entries()
    {
        using var db = _app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext();
        return db.CalendarEntries.OrderBy(entry => entry.Date).ToList();
    }

    [Fact]
    public async Task The_menu_links_to_the_step_and_a_guest_signs_in_first()
    {
        var client = Client();

        Assert.Contains($"<a class=\"ui-btn ui-btn-lime ui-menu-take\" href=\"{Step}\"", await PageAsync(client, "/menus/m-1"));
        var guest = await client.GetAsync($"{Step}?{Week}");
        Assert.Equal(HttpStatusCode.Redirect, guest.StatusCode);
        Assert.Equal($"/login?ReturnUrl={Uri.EscapeDataString($"{Step}?{Week}")}", guest.Headers.Location!.PathAndQuery);
        var post = await PostAsync(client, Add, list: true, token: false);
        Assert.Equal($"/login?returnUrl={Uri.EscapeDataString($"{Step}?{Week}&list=1")}", post.Headers.Location!.OriginalString);
        Assert.Empty(Entries());
    }

    [Fact]
    public async Task Adds_what_the_preview_says_and_ignores_forged_dishes()
    {
        var client = await SignedInAsync();
        var preview = await PageAsync(client, $"{Step}?{Week}");
        Assert.Contains("28 грудня 2026 – 3 січня 2027", preview);
        Assert.Contains("Додамо 2 страви:", preview);
        Assert.Contains("Пропустимо, бо рецепт недоступний:", preview);

        var forged = new Dictionary<string, string> { ["recipeId"] = "varenyky", ["userId"] = "someone", ["dishes"] = "1" };
        var done = await PostAsync(client, Add, extra: forged);

        Assert.Equal("/calendar?week=2026-12-28&added=2&there=0", done.Headers.Location!.OriginalString);
        Assert.Equal(["2026-12-28 borscht-ua 3", "2027-01-01 plov-pork 3"],
            Entries().Select(entry => $"{entry.Date:yyyy-MM-dd} {entry.RecipeId} {entry.Servings}"));
        var again = await PostAsync(client, Add, servings: "9", list: true);
        Assert.Equal("/calendar?week=2026-12-28&added=0&there=2&listed=1", again.Headers.Location!.OriginalString);
        Assert.Equal([3, 3], Entries().Select(entry => entry.Servings));

        var after = await PageAsync(client, $"{Step}?{Week}");
        Assert.Contains("усі доступні страви меню вже є в цьому тижні", after);
        Assert.Matches("<button class=\"ui-btn ui-btn-lime\" disabled", after);
    }

    [Fact]
    public async Task A_day_listed_only_for_a_recipe_that_is_gone_is_not_said_to_be_listed_and_leaves_the_list()
    {
        var client = await SignedInAsync();
        var store = _app.Services.GetRequiredService<UserStore>();
        string id;
        using (var db = _app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext())
        {
            id = db.Users.Single().Id;
        }

        await store.SetCalendarEntryAsync(id, new(2026, 12, 28), Meal.Dinner, "gone", 1);
        await store.AddListDayAsync(id, new(2026, 12, 28));

        Assert.DoesNotContain("Уже в списку покупок", await PageAsync(client, $"{Step}?{Week}"));
        await PostAsync(client, Add);

        Assert.Empty(await store.GetListDaysAsync(id));
    }

    [Theory]
    [InlineData("shownWeek", "2026-12-23")]
    [InlineData("shownServings", "2")]
    [InlineData("shownWeek", null)]
    [InlineData("shownServings", null)]
    public async Task Values_that_were_not_shown_are_previewed_first(string field, string? shown)
    {
        var client = await SignedInAsync();
        var fields = new Dictionary<string, string>
        {
            ["week"] = "2026-12-30",
            ["servings"] = "3",
            ["shownWeek"] = "2026-12-30",
            ["shownServings"] = "3",
            ["list"] = "1",
            ["__RequestVerificationToken"] = Token(await client.GetStringAsync(Step))
        };
        if (shown == null)
        {
            fields.Remove(field);
        }
        else
        {
            fields[field] = shown;
        }

        var done = await client.PostAsync(Add, new FormUrlEncodedContent(fields));

        Assert.Equal($"{Step}?{Week}&list=1&changed=1", done.Headers.Location!.OriginalString);
        var page = await PageAsync(client, done.Headers.Location.OriginalString);
        Assert.Matches("role=\"alert\"[^>]*>Тиждень або порції змінилися", page);
        Assert.Matches("<input type=\"checkbox\" name=\"list\" value=\"1\" checked", page);
        Assert.Empty(Entries());
    }

    [Fact]
    public async Task A_change_to_a_week_that_has_the_whole_menu_focuses_why_there_is_nothing_to_add()
    {
        var client = await SignedInAsync();
        await PostAsync(client, Add);

        var done = await PostAsync(client, Add, extra: new() { ["shownServings"] = "2" });

        var page = await PageAsync(client, done.Headers.Location!.OriginalString);
        Assert.DoesNotContain("Тиждень або порції змінилися", page);
        Assert.Matches("<p id=\"menu-nothing\" tabindex=\"-1\" autofocus[^>]*>Додавати нічого", page);
    }

    [Fact]
    public async Task The_show_button_and_so_enter_only_previews()
    {
        var client = await SignedInAsync();

        var done = await PostAsync(client, Add, extra: new() { ["show"] = "1" });

        Assert.Equal($"{Step}?{Week}", done.Headers.Location!.OriginalString);
        var page = await PageAsync(client, done.Headers.Location.OriginalString);
        // The first button of the form is the one Enter presses.
        Assert.Contains("name=\"show\"", Regex.Match(page, "<button class=\"ui-btn ui-btn-[^l][^>]*>Показати").Value);
        Assert.True(page.IndexOf("name=\"show\"", StringComparison.Ordinal) < page.IndexOf(">Додати в календар</button>", StringComparison.Ordinal));
        Assert.Contains("вечеря, пʼятниця 1 січня: Плов", page);
        Assert.Contains("Ці дні: понеділок 28 грудня, пʼятниця 1 січня.", page);
        Assert.Empty(Entries());
    }

    [Theory]
    [InlineData("2000-01-01")]
    [InlineData("2000-01-02")]
    public async Task The_first_days_of_2000_can_be_added_although_their_week_starts_earlier(string day)
    {
        var client = await SignedInAsync();
        var preview = await PageAsync(client, $"{Step}?week={day}&servings=3");
        Assert.Contains($"name=\"shownWeek\" value=\"{day}\"", preview);

        var done = await PostAsync(client, Add, day);

        Assert.Equal("/calendar?week=1999-12-27&added=2&there=0", done.Headers.Location!.OriginalString);
        Assert.Equal(2, Entries().Count);
    }

    [Fact]
    public async Task A_menu_with_no_available_dish_adds_nothing()
    {
        var client = await SignedInAsync();

        Assert.Contains("у меню немає доступних страв", await PageAsync(client, "/menus/gone/calendar"));
        await PostAsync(client, "/menus/gone/calendar/add");

        Assert.Empty(Entries());
    }

    [Theory]
    [InlineData("", "3")]
    [InlineData("1999-12-31", "3")]
    [InlineData("9999-12-20", "3")]
    [InlineData("2026-13-01", "3")]
    [InlineData("<b>", "3")]
    [InlineData("2026-12-30", "0")]
    [InlineData("2026-12-30", "21")]
    [InlineData("2026-12-30", "-1")]
    [InlineData("2026-12-30", "2.5")]
    [InlineData("2026-12-30", "")]
    public async Task Bad_values_write_nothing_and_the_page_says_so(string week, string servings)
    {
        var client = await SignedInAsync();

        var done = await PostAsync(client, Add, week, servings);

        var page = await PageAsync(client, done.Headers.Location!.OriginalString);
        Assert.Matches("role=\"alert\"[^>]*>(Вибери дату тижня|Порцій має бути)", page);
        Assert.DoesNotContain(">Додати в календар</button>", page);
        Assert.Empty(Entries());
    }

    [Theory]
    [InlineData(false, "&error=save")]
    [InlineData(true, "")] // only the preview was asked for: nothing failed to save
    public async Task Unreadable_menus_are_reported_as_a_failed_save_only_for_an_add(bool show, string error)
    {
        var client = await SignedInAsync();
        var token = Token(await client.GetStringAsync(Step));
        _menus.Broken = true; // after the preview, which is where the token comes from

        var fields = new Dictionary<string, string>
        {
            ["week"] = "2026-12-30",
            ["servings"] = "3",
            ["__RequestVerificationToken"] = token
        };
        if (show)
        {
            fields["show"] = "1";
        }

        var done = await client.PostAsync(Add, new FormUrlEncodedContent(fields));

        Assert.Equal(HttpStatusCode.Redirect, done.StatusCode);
        Assert.Equal($"{Step}?{Week}{error}", done.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Without_the_antiforgery_token_or_with_an_unknown_menu_nothing_is_written()
    {
        var client = await SignedInAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(client, Add, token: false)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(client, "/menus/no-such/calendar/add")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/menus/no-such/calendar")).StatusCode);
        Assert.Empty(Entries());
    }
}
