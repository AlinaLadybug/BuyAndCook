using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using BuyAndCook.Application.Abstractions;
using BuyAndCook.Domain.Models;
using BuyAndCook.Infrastructure.Services;
using BuyAndCook.Web.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BuyAndCook.Web.Tests;

public sealed class ApiTests : IDisposable
{
    private const string Password = "Test-password-1";
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"api-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _app;

    public ApiTests() => _app = Start(authPerMinute: 100);

    private WebApplicationFactory<Program> Start(int authPerMinute) => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database:Path", _path);
        builder.UseSetting("SilpoMcp:UseStub", "true");
        builder.UseSetting("RateLimits:AuthPerMinute", authPerMinute.ToString());
    });

    public void Dispose()
    {
        _app.Dispose();
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(HttpClient Client, JsonElement Tokens)> SignUpAsync(string email)
    {
        var client = _app.CreateClient();
        var credentials = new { email, password = Password };
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/register", credentials)).StatusCode);
        var tokens = await JsonAsync(await client.PostAsJsonAsync("/api/auth/login", credentials));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("accessToken").GetString());
        return (client, tokens);
    }

    private static async Task<int> StepsAsync(HttpClient client) =>
        (await JsonAsync(await client.GetAsync("/api/recipes/plov-pork"))).GetProperty("steps").GetArrayLength();

    private static string[] Ids(JsonElement plan) => plan.GetProperty("recipeIds").EnumerateArray().Select(id => id.GetString()!).ToArray();

    [Fact]
    public async Task Register_login_and_refresh_return_tokens()
    {
        var (client, tokens) = await SignUpAsync("a@example.com");
        Assert.Equal("Bearer", tokens.GetProperty("tokenType").GetString());
        Assert.True(tokens.GetProperty("expiresIn").GetInt32() > 0);

        var refreshed = await JsonAsync(await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = tokens.GetProperty("refreshToken").GetString() }));
        Assert.NotEqual("", refreshed.GetProperty("accessToken").GetString());
    }

    [Fact]
    public async Task Bad_credentials_are_refused_with_json()
    {
        var client = _app.CreateClient();
        var invalid = await client.PostAsJsonAsync("/api/auth/register", new { email = "a@example.com", password = "short" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.True((await invalid.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("errors", out _));

        var login = await client.PostAsJsonAsync("/api/auth/login", new { email = "a@example.com", password = Password });
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.NotEqual("text/html", login.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Recipes_are_public()
    {
        var client = _app.CreateClient();
        var list = await JsonAsync(await client.GetAsync("/api/recipes"));
        var first = list[0];
        var recipe = await JsonAsync(await client.GetAsync("/api/recipes/plov-pork"));

        Assert.True(first.GetProperty("ingredientCount").GetInt32() > 0);
        Assert.True(first.TryGetProperty("imageUrl", out _));
        Assert.True(recipe.GetProperty("ingredients")[0].TryGetProperty("unit", out _));
        Assert.NotEqual("", recipe.GetProperty("sourceUrl").GetString());
        Assert.Equal("Світлана Ярова", recipe.GetProperty("author").GetString());
        Assert.Equal(0, recipe.GetProperty("steps").GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/recipes/nope")).StatusCode);

        var (signedIn, _) = await SignUpAsync("a@example.com");
        Assert.True(await StepsAsync(signedIn) > 0);
        Assert.Equal(0, await StepsAsync(client));
        Assert.True(await StepsAsync(signedIn) > 0);
    }

    [Fact]
    public async Task Every_bundled_recipe_has_an_author()
    {
        var recipes = await _app.Services.GetRequiredService<IRecipeProvider>().GetRecipesAsync();

        Assert.NotEmpty(recipes);
        Assert.All(recipes, recipe => Assert.False(string.IsNullOrWhiteSpace(recipe.Author)));
    }

    [Fact]
    public async Task A_recipe_without_an_author_still_loads()
    {
        var recipes = await new RecipeDataService(new NoAuthor()).GetRecipesAsync();

        Assert.Null(Assert.Single(recipes).Author);
    }

    private sealed class NoAuthor : IRecipeDataSource
    {
        public Task<Stream> OpenStreamAsync() => Task.FromResult<Stream>(
            new MemoryStream("""{ "recipes": [ { "id": "src-1", "name": "Борщ" } ] }"""u8.ToArray()));
    }

    [Fact]
    public async Task A_rejected_token_is_not_a_guest()
    {
        var client = _app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "invalid");

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/recipes/plov-pork")).StatusCode);
    }

    [Fact]
    public async Task The_website_cookie_also_shows_the_steps()
    {
        var client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var page = await client.GetStringAsync("/login");
        var registered = await client.PostAsync("/account/register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["email"] = "a@example.com",
            ["password"] = Password,
            ["__RequestVerificationToken"] = Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value
        }));
        Assert.Equal(HttpStatusCode.Redirect, registered.StatusCode);

        Assert.True(await StepsAsync(client) > 0);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "invalid");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/recipes/plov-pork")).StatusCode);

        var app = _app.CreateClient();
        var tokens = await JsonAsync(await app.PostAsJsonAsync("/api/auth/login", new { email = "a@example.com", password = Password }));
        app.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await app.DeleteAsync("/api/account")).StatusCode);

        // The same cookie, now without an account: a guest.
        client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(0, await StepsAsync(client));
    }

    [Fact]
    public async Task Plan_and_shopping_list_belong_to_the_signed_in_user()
    {
        var (first, _) = await SignUpAsync("a@example.com");
        var (second, _) = await SignUpAsync("b@example.com");

        Assert.Equal(HttpStatusCode.NoContent, (await first.PutAsync("/api/plan/plov-pork", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await first.PutAsync("/api/plan/nope", null)).StatusCode);

        Assert.Equal(new[] { "plov-pork" }, Ids(await JsonAsync(await first.GetAsync("/api/plan"))));
        Assert.Empty(Ids(await JsonAsync(await second.GetAsync("/api/plan"))));
        var items = (await JsonAsync(await first.GetAsync("/api/shopping-list"))).GetProperty("items");
        Assert.True(items.GetArrayLength() > 0);
        Assert.True(items[0].TryGetProperty("quantity", out _));
        Assert.Equal(0, (await JsonAsync(await second.GetAsync("/api/shopping-list"))).GetProperty("items").GetArrayLength());

        Assert.Equal(HttpStatusCode.NoContent, (await second.DeleteAsync("/api/plan/plov-pork")).StatusCode);
        Assert.Single(Ids(await JsonAsync(await first.GetAsync("/api/plan"))));
        Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync("/api/plan/plov-pork")).StatusCode);
        Assert.Empty(Ids(await JsonAsync(await first.GetAsync("/api/plan"))));
    }

    [Fact]
    public async Task Saved_recipes_belong_to_the_signed_in_user()
    {
        var (first, _) = await SignUpAsync("a@example.com");
        var (second, _) = await SignUpAsync("b@example.com");

        Assert.Equal(HttpStatusCode.NoContent, (await first.PutAsync("/api/saved/plov-pork", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await first.PutAsync("/api/saved/plov-pork", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await first.PutAsync("/api/saved/nope", null)).StatusCode);

        Assert.Equal(new[] { "plov-pork" }, Ids(await JsonAsync(await first.GetAsync("/api/saved"))));
        Assert.Empty(Ids(await JsonAsync(await second.GetAsync("/api/saved"))));
        Assert.Equal(HttpStatusCode.NoContent, (await second.DeleteAsync("/api/saved/plov-pork")).StatusCode);
        Assert.Single(Ids(await JsonAsync(await first.GetAsync("/api/saved"))));
        Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync("/api/saved/plov-pork")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync("/api/saved/plov-pork")).StatusCode);
        Assert.Empty(Ids(await JsonAsync(await first.GetAsync("/api/saved"))));
    }

    private const string Week = "/api/calendar?from=2026-12-28&to=2027-01-03";

    private static async Task<string[]> EntriesAsync(HttpClient client, string url = Week) =>
        (await JsonAsync(await client.GetAsync(url))).GetProperty("entries").EnumerateArray()
        .Select(entry => entry.GetRawText()).ToArray();

    [Fact]
    public async Task The_calendar_belongs_to_the_signed_in_user()
    {
        var (first, _) = await SignUpAsync("a@example.com");
        var (second, _) = await SignUpAsync("b@example.com");
        const string lunch = "/api/calendar/2026-12-31/lunch/plov-pork";

        Assert.Equal(HttpStatusCode.NoContent, (await first.PutAsJsonAsync(lunch, new { servings = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await first.PutAsJsonAsync(lunch, new { servings = 4 })).StatusCode);

        Assert.Equal(new[] { """{"date":"2026-12-31","meal":"lunch","recipeId":"plov-pork","servings":4}""" }, await EntriesAsync(first));
        Assert.Empty(await EntriesAsync(second));
        Assert.Equal(HttpStatusCode.NoContent, (await second.DeleteAsync(lunch)).StatusCode);
        Assert.Single(await EntriesAsync(first));

        // A recipe that left the dataset.
        var users = await first.GetFromJsonAsync<JsonElement>("/api/auth/manage/info");
        await using (var db = await _app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            var id = (await db.Users.SingleAsync(user => user.Email == users.GetProperty("email").GetString())).Id;
            await _app.Services.GetRequiredService<UserStore>().SetCalendarEntryAsync(id, new(2026, 12, 31), Meal.Lunch, "gone", 1);
        }

        Assert.Single(await EntriesAsync(first));
        Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync(lunch)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync(lunch)).StatusCode);
        Assert.Empty(await EntriesAsync(first));
        Assert.Empty(Ids(await JsonAsync(await first.GetAsync("/api/plan"))));
    }

    [Fact]
    public async Task List_days_count_only_dishes_of_known_recipes()
    {
        var (client, _) = await SignUpAsync("a@example.com");
        await client.PutAsJsonAsync("/api/calendar/2026-12-31/lunch/plov-pork", new { servings = 2 });
        await client.PutAsJsonAsync("/api/calendar/2027-01-01/lunch/plov-pork", new { servings = 2 });
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync("/api/list-days/2026-12-31", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync("/api/list-days/2027-01-01", null)).StatusCode);
        var store = _app.Services.GetRequiredService<UserStore>();
        await using var db = await _app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        var id = (await db.Users.SingleAsync()).Id;
        await store.SetCalendarEntryAsync(id, new(2026, 12, 31), Meal.Dinner, "gone", 1);
        // The last known dish of the second day left the catalogue: nothing is deleted on reading.
        await store.SetCalendarEntryAsync(id, new(2027, 1, 1), Meal.Dinner, "gone", 1);
        await db.CalendarEntries.Where(entry => entry.Date == new DateOnly(2027, 1, 1) && entry.RecipeId == "plov-pork").ExecuteDeleteAsync();

        var days = (await JsonAsync(await client.GetAsync("/api/list-days"))).GetProperty("dates");
        Assert.Equal("2026-12-31", Assert.Single(days.EnumerateArray()).GetString());
        Assert.Equal(2, await db.ListDays.CountAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/calendar/2026-12-31/lunch/plov-pork")).StatusCode);
        Assert.Equal(new DateOnly(2027, 1, 1), (await db.ListDays.AsNoTracking().SingleAsync()).Date);
    }

    [Fact]
    public async Task A_dish_added_to_a_day_with_a_stale_list_row_does_not_list_the_day()
    {
        var (client, _) = await SignUpAsync("a@example.com");
        var store = _app.Services.GetRequiredService<UserStore>();
        await using var db = await _app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        var id = (await db.Users.SingleAsync()).Id;
        await store.SetCalendarEntryAsync(id, new(2026, 12, 31), Meal.Lunch, "gone", 1);
        await store.AddListDayAsync(id, new(2026, 12, 31));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsync("/api/list-days/2026-12-31", null)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PutAsJsonAsync("/api/calendar/2026-12-31/dinner/plov-pork", new { servings = 2 })).StatusCode);

        Assert.Empty(await db.ListDays.ToListAsync());
    }

    [Fact]
    public async Task A_calendar_change_with_a_broken_recipe_file_keeps_the_day_on_the_list()
    {
        var recipes = Path.Combine(Path.GetTempPath(), $"api-{Guid.NewGuid():N}.json");
        File.WriteAllText(recipes, "{}");
        try
        {
            using var app = _app.WithWebHostBuilder(builder => builder.UseSetting("Recipes:Path", recipes));
            var client = app.CreateClient();
            var credentials = new { email = "a@example.com", password = Password };
            await client.PostAsJsonAsync("/api/auth/register", credentials);
            var tokens = await JsonAsync(await client.PostAsJsonAsync("/api/auth/login", credentials));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("accessToken").GetString());
            var store = app.Services.GetRequiredService<UserStore>();
            await using var db = await app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
            var id = (await db.Users.SingleAsync()).Id;
            await store.SetCalendarEntryAsync(id, new(2026, 12, 31), Meal.Lunch, "plov-pork", 1);
            await store.SetCalendarEntryAsync(id, new(2026, 12, 31), Meal.Dinner, "greek-salad", 1);
            await store.AddListDayAsync(id, new(2026, 12, 31));

            var removed = await client.DeleteAsync("/api/calendar/2026-12-31/lunch/plov-pork");

            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
            Assert.Equal(new DateOnly(2026, 12, 31), Assert.Single(await store.GetListDaysAsync(id)));
        }
        finally
        {
            File.Delete(recipes);
        }
    }

    [Fact]
    public async Task A_dish_moves_with_its_servings_for_its_owner_only()
    {
        var (first, _) = await SignUpAsync("a@example.com");
        var (second, _) = await SignUpAsync("b@example.com");
        const string move = "/api/calendar/2026-12-31/lunch/plov-pork/move";
        var saturday = new { date = "2027-01-02", meal = "dinner" };
        await first.PutAsJsonAsync("/api/calendar/2026-12-31/lunch/plov-pork", new { servings = 6 });
        await first.PutAsJsonAsync("/api/calendar/2027-01-01/lunch/plov-pork", new { servings = 1 });

        var occupied = await first.PostAsJsonAsync(move, new { date = "2027-01-01", meal = "lunch" });
        Assert.Equal(HttpStatusCode.Conflict, occupied.StatusCode);
        Assert.True((await occupied.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("Occupied", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await second.PostAsJsonAsync(move, saturday)).StatusCode);
        Assert.Empty(await EntriesAsync(second));

        Assert.Equal(HttpStatusCode.NoContent, (await first.PostAsJsonAsync(move, saturday)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await first.PostAsJsonAsync(move, saturday)).StatusCode);
        Assert.Equal(new[]
        {
            """{"date":"2027-01-01","meal":"lunch","recipeId":"plov-pork","servings":1}""",
            """{"date":"2027-01-02","meal":"dinner","recipeId":"plov-pork","servings":6}"""
        }, await EntriesAsync(first));
    }

    [Theory]
    [InlineData("GET", "/api/calendar", null, HttpStatusCode.BadRequest)]
    [InlineData("GET", "/api/calendar?from=2026-12-28", null, HttpStatusCode.BadRequest)]
    [InlineData("GET", "/api/calendar?from=2026-13-01&to=2027-01-03", null, HttpStatusCode.BadRequest)]
    [InlineData("GET", "/api/calendar?from=2027-01-03&to=2027-01-02", null, HttpStatusCode.BadRequest)]
    [InlineData("GET", "/api/calendar?from=2027-01-01&to=2027-02-01", null, HttpStatusCode.BadRequest)]
    [InlineData("GET", "/api/calendar?from=2027-01-01&to=2027-01-31", null, HttpStatusCode.OK)]
    [InlineData("PUT", "/api/calendar/2027-01-01/lunch/nope", """{"servings":1}""", HttpStatusCode.NotFound)]
    [InlineData("PUT", "/api/calendar/2027-01-01/supper/plov-pork", """{"servings":1}""", HttpStatusCode.NotFound)]
    [InlineData("PUT", "/api/calendar/2027-01-01/1/plov-pork", """{"servings":1}""", HttpStatusCode.NotFound)]
    [InlineData("PUT", "/api/calendar/01.01.2027/lunch/plov-pork", """{"servings":1}""", HttpStatusCode.BadRequest)]
    [InlineData("PUT", "/api/calendar/2027-01-01/lunch/plov-pork", """{"servings":0}""", HttpStatusCode.BadRequest)]
    [InlineData("PUT", "/api/calendar/2027-01-01/lunch/plov-pork", """{"servings":21}""", HttpStatusCode.BadRequest)]
    [InlineData("PUT", "/api/calendar/2027-01-01/lunch/plov-pork", "{}", HttpStatusCode.BadRequest)]
    [InlineData("PUT", "/api/calendar/2027-01-01/lunch/plov-pork", "{", HttpStatusCode.BadRequest)]
    [InlineData("DELETE", "/api/calendar/2027-02-30/lunch/plov-pork", null, HttpStatusCode.BadRequest)]
    [InlineData("DELETE", "/api/calendar/2027-01-01/supper/plov-pork", null, HttpStatusCode.NotFound)]
    [InlineData("POST", "/api/calendar/2027-02-30/lunch/plov-pork/move", """{"date":"2027-01-01","meal":"lunch"}""", HttpStatusCode.BadRequest)]
    [InlineData("POST", "/api/calendar/2027-01-01/lunch/plov-pork/move", """{"date":"01.01.2027","meal":"lunch"}""", HttpStatusCode.BadRequest)]
    [InlineData("POST", "/api/calendar/2027-01-01/lunch/plov-pork/move", """{"meal":"lunch"}""", HttpStatusCode.BadRequest)]
    [InlineData("POST", "/api/calendar/2027-01-01/supper/plov-pork/move", """{"date":"2027-01-01","meal":"lunch"}""", HttpStatusCode.NotFound)]
    [InlineData("POST", "/api/calendar/2027-01-01/lunch/plov-pork/move", """{"date":"2027-01-01","meal":"supper"}""", HttpStatusCode.NotFound)]
    [InlineData("POST", "/api/calendar/2027-01-01/lunch/plov-pork/move", """{"date":"2027-01-02","meal":"lunch"}""", HttpStatusCode.NotFound)]
    [InlineData("POST", "/api/calendar/weeks/2027-02-30/move", """{"date":"2027-01-11"}""", HttpStatusCode.BadRequest)]
    [InlineData("POST", "/api/calendar/weeks/2027-01-01/move", """{"date":"11.01.2027"}""", HttpStatusCode.BadRequest)]
    [InlineData("POST", "/api/calendar/weeks/2027-01-01/move", "{}", HttpStatusCode.BadRequest)]
    [InlineData("POST", "/api/calendar/weeks/2027-01-01/move", """{"date":"9999-12-31"}""", HttpStatusCode.BadRequest)]
    [InlineData("POST", "/api/calendar/weeks/2027-01-01/move", """{"date":"2026-12-28"}""", HttpStatusCode.BadRequest)]
    [InlineData("POST", "/api/calendar/weeks/2027-01-01/move", """{"date":"2027-01-11"}""", HttpStatusCode.NotFound)]
    public async Task Calendar_input_is_checked(string method, string url, string? body, HttpStatusCode expected)
    {
        var (client, _) = await SignUpAsync("a@example.com");
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        request.Content = body == null ? null : new StringContent(body, null, "application/json");

        var response = await client.SendAsync(request);

        Assert.Equal(expected, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_week_moves_for_its_owner_only_and_reports_what_stayed()
    {
        var (first, _) = await SignUpAsync("a@example.com");
        var (second, _) = await SignUpAsync("b@example.com");
        await first.PutAsJsonAsync("/api/calendar/2027-01-01/lunch/plov-pork", new { servings = 5 });
        await first.PutAsJsonAsync("/api/calendar/2027-01-01/dinner/greek-salad", new { servings = 2 });
        await first.PutAsJsonAsync("/api/calendar/2027-01-08/lunch/plov-pork", new { servings = 1 });
        await second.PutAsJsonAsync("/api/calendar/2027-01-01/lunch/plov-pork", new { servings = 3 });

        var result = await JsonAsync(await first.PostAsJsonAsync("/api/calendar/weeks/2026-12-28/move", new { date = "2027-01-10" }));

        Assert.Equal("""[{"date":"2027-01-08","meal":"dinner","recipeId":"greek-salad","servings":2}]""", result.GetProperty("moved").GetRawText());
        Assert.Equal("""[{"date":"2027-01-01","meal":"lunch","recipeId":"plov-pork","servings":5}]""", result.GetProperty("stayed").GetRawText());
        var all = await first.PostAsJsonAsync("/api/calendar/weeks/2027-01-01/move", new { date = "2027-01-08" });
        Assert.Equal(HttpStatusCode.Conflict, all.StatusCode);
        Assert.True((await all.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("Occupied", out _));
        var other = await JsonAsync(await second.GetAsync("/api/calendar?from=2026-12-28&to=2027-01-17"));
        Assert.Equal("""[{"date":"2027-01-01","meal":"lunch","recipeId":"plov-pork","servings":3}]""", other.GetProperty("entries").GetRawText());
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _app.CreateClient().PostAsJsonAsync("/api/calendar/weeks/2027-01-01/move", new { date = "2027-01-11" })).StatusCode);
    }

    [Fact]
    public async Task List_days_add_their_dishes_to_the_shopping_list_of_their_owner()
    {
        var (first, _) = await SignUpAsync("a@example.com");
        var (second, _) = await SignUpAsync("b@example.com");
        await first.PutAsJsonAsync("/api/calendar/2027-01-01/lunch/greek-salad", new { servings = 2 });
        await first.PutAsync("/api/plan/greek-salad", null);

        var empty = await first.PutAsync("/api/list-days/2027-01-02", null);
        Assert.Equal(HttpStatusCode.Conflict, empty.StatusCode);
        Assert.True((await empty.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("EmptyDay", out _));
        Assert.Equal(HttpStatusCode.Conflict, (await second.PutAsync("/api/list-days/2027-01-01", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await first.PutAsync("/api/list-days/01.01.2027", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await first.DeleteAsync("/api/list-days/2027-02-30")).StatusCode);
        Assert.Empty(await DatesAsync(first));
        Assert.Equal("3", await TomatoesAsync(first));

        Assert.Equal(HttpStatusCode.NoContent, (await first.PutAsync("/api/list-days/2027-01-01", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await first.PutAsync("/api/list-days/2027-01-01", null)).StatusCode);
        Assert.Equal(new[] { "2027-01-01" }, await DatesAsync(first));
        Assert.Empty(await DatesAsync(second));
        // The planned salad whole (3), the one of the day for 2 of its 4 servings.
        Assert.Equal("4.5", await TomatoesAsync(first));
        await first.PutAsJsonAsync("/api/calendar/2027-01-01/lunch/greek-salad", new { servings = 6 });
        Assert.Equal("7.5", await TomatoesAsync(first));

        Assert.Equal(HttpStatusCode.NoContent, (await second.DeleteAsync("/api/list-days/2027-01-01")).StatusCode);
        Assert.Single(await DatesAsync(first));
        Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync("/api/list-days/2027-01-01")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync("/api/list-days/2027-01-01")).StatusCode);
        Assert.Equal("3", await TomatoesAsync(first));
    }

    [Theory]
    [InlineData("DELETE", "/api/plan/greek-salad", null)]
    [InlineData("POST", "/api/calendar/2027-01-01/lunch/greek-salad/move", """{"date":"2027-01-02","meal":"lunch"}""")]
    [InlineData("DELETE", "/api/calendar/2027-01-01/lunch/greek-salad", null)]
    [InlineData("DELETE", "/api/list-days/2027-01-01", null)]
    [InlineData("POST", "/api/calendar/weeks/2027-01-01/move", """{"date":"2027-01-08"}""")]
    public async Task A_removal_forgets_the_ticks_of_what_left_the_list(string method, string url, string? body)
    {
        var (client, _) = await SignUpAsync("a@example.com");
        // The dish is on the list once: through the plan, or through a listed day.
        if (url.StartsWith("/api/plan/"))
        {
            await client.PutAsync(url, null);
        }
        else
        {
            await client.PutAsJsonAsync("/api/calendar/2027-01-01/lunch/greek-salad", new { servings = 1 });
            await client.PutAsync("/api/list-days/2027-01-01", null);
        }

        await using var db = await _app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        var userId = (await db.Users.SingleAsync()).Id;
        var store = _app.Services.GetRequiredService<UserStore>();
        await store.SetTickAsync(userId, new Ingredient("Помідори", 1, "шт"));
        Assert.Single(await store.GetTicksAsync(userId));
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        request.Content = body == null ? null : new StringContent(body, null, "application/json");

        Assert.True((await client.SendAsync(request)).IsSuccessStatusCode);

        Assert.Empty(await store.GetTicksAsync(userId));
    }

    private static async Task<string[]> DatesAsync(HttpClient client) =>
        (await JsonAsync(await client.GetAsync("/api/list-days"))).GetProperty("dates").EnumerateArray().Select(date => date.GetString()!).ToArray();

    private static async Task<string> TomatoesAsync(HttpClient client) =>
        (await JsonAsync(await client.GetAsync("/api/shopping-list"))).GetProperty("items").EnumerateArray()
        .Single(item => item.GetProperty("name").GetString() == "Помідори").GetProperty("quantity").GetRawText();

    [Fact]
    public async Task Deleting_the_account_removes_its_list_days()
    {
        var (first, _) = await SignUpAsync("a@example.com");
        var (second, _) = await SignUpAsync("b@example.com");
        foreach (var client in new[] { first, second })
        {
            await client.PutAsJsonAsync("/api/calendar/2027-01-01/dinner/plov-pork", new { servings = 1 });
            await client.PutAsync("/api/list-days/2027-01-01", null);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync("/api/account")).StatusCode);

        await using var db = await _app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        var left = Assert.Single(await db.ListDays.ToListAsync());
        Assert.Equal((await db.Users.SingleAsync()).Id, left.UserId);
    }

    [Fact]
    public async Task Deleting_the_account_removes_its_calendar()
    {
        var (first, _) = await SignUpAsync("a@example.com");
        var (second, _) = await SignUpAsync("b@example.com");
        await first.PutAsJsonAsync("/api/calendar/2027-01-01/dinner/plov-pork", new { servings = 1 });
        await second.PutAsJsonAsync("/api/calendar/2027-01-01/dinner/plov-pork", new { servings = 1 });

        Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync("/api/account")).StatusCode);

        await using var db = await _app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        var left = Assert.Single(await db.CalendarEntries.ToListAsync());
        Assert.Equal((await db.Users.SingleAsync()).Id, left.UserId);
    }

    [Fact]
    public async Task Deleting_the_account_removes_its_saved_recipes()
    {
        var (first, _) = await SignUpAsync("a@example.com");
        var (second, _) = await SignUpAsync("b@example.com");
        await first.PutAsync("/api/saved/plov-pork", null);
        await second.PutAsync("/api/saved/plov-pork", null);

        Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync("/api/account")).StatusCode);

        await using var db = await _app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        var left = Assert.Single(await db.SavedRecipes.ToListAsync());
        Assert.Equal((await db.Users.SingleAsync()).Id, left.UserId);
    }

    [Fact]
    public async Task Deleting_the_account_ends_its_access()
    {
        var (client, tokens) = await SignUpAsync("a@example.com");
        await client.PutAsync("/api/plan/plov-pork", null);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/account")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsync("/api/plan/plov-pork", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/recipes/plov-pork")).StatusCode);
        var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = tokens.GetProperty("refreshToken").GetString() });
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    [Theory]
    [InlineData("DELETE", "/api/account", HttpStatusCode.Unauthorized)]
    [InlineData("GET", "/api/plan", HttpStatusCode.Unauthorized)]
    [InlineData("PUT", "/api/plan/plov-pork", HttpStatusCode.Unauthorized)]
    [InlineData("DELETE", "/api/plan/plov-pork", HttpStatusCode.Unauthorized)]
    [InlineData("GET", "/api/shopping-list", HttpStatusCode.Unauthorized)]
    [InlineData("GET", "/api/saved", HttpStatusCode.Unauthorized)]
    [InlineData("PUT", "/api/saved/plov-pork", HttpStatusCode.Unauthorized)]
    [InlineData("DELETE", "/api/saved/plov-pork", HttpStatusCode.Unauthorized)]
    [InlineData("GET", "/api/calendar?from=2026-12-28&to=2027-01-03", HttpStatusCode.Unauthorized)]
    [InlineData("PUT", "/api/calendar/2027-01-01/lunch/plov-pork", HttpStatusCode.Unauthorized)]
    [InlineData("DELETE", "/api/calendar/2027-01-01/lunch/plov-pork", HttpStatusCode.Unauthorized)]
    [InlineData("POST", "/api/calendar/2027-01-01/lunch/plov-pork/move", HttpStatusCode.Unauthorized)]
    [InlineData("GET", "/api/auth/manage/info", HttpStatusCode.Unauthorized)]
    [InlineData("GET", "/api/nope", HttpStatusCode.NotFound)]
    public async Task Errors_are_never_html(string method, string url, HttpStatusCode expected)
    {
        var client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), url));

        Assert.Equal(expected, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_broken_body_is_a_400_without_html()
    {
        var response = await _app.CreateClient().PostAsync("/api/auth/login", new StringContent("{", null, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Sign_in_attempts_are_limited()
    {
        using var app = Start(authPerMinute: 2);
        var client = app.CreateClient();
        var body = new { email = "a@example.com", password = Password };
        await client.PostAsJsonAsync("/api/auth/login", body);
        await client.PostAsJsonAsync("/api/auth/login", body);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync("/api/auth/login", body)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/recipes")).StatusCode);
    }

    [Theory]
    [InlineData("http://localhost:8081", true)]
    [InlineData("https://elsewhere.example", false)]
    public async Task Only_the_configured_origin_may_call_from_a_browser(string origin, bool allowed)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/plan");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        request.Headers.Add("Access-Control-Request-Headers", "authorization");

        var response = await _app.CreateClient().SendAsync(request);

        Assert.Equal(allowed, response.Headers.Contains("Access-Control-Allow-Origin"));
    }
}
