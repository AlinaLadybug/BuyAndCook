using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using BuyAndCook.Application.Abstractions;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace BuyAndCook.Web.Tests;

/// <summary>The limits and the rows of own recipes, on the store.</summary>
public sealed class OwnRecipeStoreTests : IDisposable
{
    private static readonly DateOnly Day = new(2026, 12, 31);
    private readonly TestDatabase _database = new();
    private readonly UserStore _store;

    public OwnRecipeStoreTests()
    {
        _store = new UserStore(_database);
        using var db = _database.CreateDbContext();
        db.Users.AddRange(new IdentityUser("a") { Id = "a" }, new IdentityUser("b") { Id = "b" });
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    private async Task<string> AddAsync(string user, string name = "Мій суп") =>
        (await _store.AddOwnRecipeAsync(user, new(name, [new("Морква", 2, "шт")], ["Звари."]))).Id!;

    private static string Text(int length) => new('a', length);

    private static Ingredient[] Ingredients(int count) => Enumerable.Range(0, count).Select(i => new Ingredient($"i{i}", 1, "г")).ToArray();

    // Name "a", no ingredients ("[]"): 32 steps of 2000 and one of `last` characters make 65536 bytes when last is 1433.
    private static OwnRecipeDraft OfSize(int last) =>
        new("a", Steps: Enumerable.Repeat(Text(2000), 32).Append(Text(last)).ToArray());

    public static TheoryData<OwnRecipeDraft, OwnRecipeError?> Borders => new()
    {
        { new(Text(200)), null },
        { new(Text(201)), OwnRecipeError.InvalidName },
        { new(null), OwnRecipeError.InvalidName },
        { new(" \u0001 "), OwnRecipeError.InvalidName },
        { new("a", Ingredients(100)), null },
        { new("a", Ingredients(101)), OwnRecipeError.TooManyIngredients },
        { new("a", [new(Text(200), 0, Text(50))]), null },
        { new("a", [new(Text(201), 1, "г")]), OwnRecipeError.InvalidIngredient },
        { new("a", [new("x", 1, Text(51))]), OwnRecipeError.InvalidIngredient },
        { new("a", [new("", 1, "г")]), OwnRecipeError.InvalidIngredient },
        { new("a", [null]), OwnRecipeError.InvalidIngredient },
        { new("a", [new("x", -1, "г")]), OwnRecipeError.InvalidIngredient },
        { new("a", [new("x", double.NaN, "г")]), OwnRecipeError.InvalidIngredient },
        { new("a", [new("x", 1_000_000, "г")]), null },
        { new("a", [new("x", 1_000_001, "г")]), OwnRecipeError.InvalidIngredient },
        { new("a", Steps: Enumerable.Repeat("s", 60).ToArray()), null },
        { new("a", Steps: Enumerable.Repeat("s", 61).ToArray()), OwnRecipeError.TooManySteps },
        { new("a", Steps: [Text(2000)]), null },
        { new("a", Steps: [Text(2001)]), OwnRecipeError.StepTooLong },
        { OfSize(1433), null },
        { OfSize(1434), OwnRecipeError.TooLarge },
        { new("a", Servings: 1, TotalMinutes: 1), null },
        { new("a", Servings: 100, TotalMinutes: 10080), null },
        { new("a", Servings: 0), OwnRecipeError.InvalidServings },
        { new("a", Servings: 101), OwnRecipeError.InvalidServings },
        { new("a", TotalMinutes: 0), OwnRecipeError.InvalidTotalMinutes },
        { new("a", TotalMinutes: 10081), OwnRecipeError.InvalidTotalMinutes },
        { new("a", SourceUrl: "http://example.com/x"), null },
        { new("a", SourceUrl: "  "), null },
        { new("a", SourceUrl: "javascript:alert(1)"), OwnRecipeError.InvalidSourceUrl },
        { new("a", SourceUrl: "ftp://example.com"), OwnRecipeError.InvalidSourceUrl },
        { new("a", SourceUrl: "/data/x"), OwnRecipeError.InvalidSourceUrl }
    };

    [Theory]
    [MemberData(nameof(Borders), DisableDiscoveryEnumeration = true)]
    public async Task Limits_hold_at_their_borders(OwnRecipeDraft draft, OwnRecipeError? error)
    {
        var added = await _store.AddOwnRecipeAsync("a", draft);

        Assert.Equal(error, added.Error);
        Assert.Equal(error == null ? 1 : 0, (await _store.GetOwnRecipesAsync("a")).Count);
    }

    [Fact]
    public async Task Text_is_trimmed_and_cleaned()
    {
        var added = await _store.AddOwnRecipeAsync("a", new(" Суп\u0000 з\nгрибами\u0007 ", [new(" Гриби\t", 1, " кг ")],
            ["  ", "Крок\r\nдругий\u009f"], " https://example.com/s ", " "));

        var recipe = (await _store.GetOwnRecipeAsync("a", added.Id!))!;

        Assert.StartsWith("own-", recipe.Id);
        Assert.True(recipe.IsOwn);
        Assert.Equal("Суп з грибами", recipe.Name);
        Assert.Equal(("Гриби", "кг"), (recipe.Ingredients[0].Name, recipe.Ingredients[0].Unit));
        Assert.Equal(new[] { "Крок  другий" }, recipe.Steps);
        Assert.Equal("https://example.com/s", recipe.SourceUrl);
        Assert.Null(recipe.Author);
    }

    [Fact]
    public async Task A_person_keeps_at_most_200_recipes_also_when_added_at_once()
    {
        for (var i = 0; i < 195; i++)
        {
            await AddAsync("a", $"r{i}");
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(() => _store.AddOwnRecipeAsync("a", new("x")))));

        Assert.Equal(5, results.Count(result => result.Error == null));
        Assert.Equal(5, results.Count(result => result.Error == OwnRecipeError.TooManyRecipes));
        Assert.Equal(200, (await _store.GetOwnRecipesAsync("a")).Count);
        Assert.Null((await _store.AddOwnRecipeAsync("b", new("x"))).Error);
    }

    private static readonly OwnRecipeDraft Submitted = new("Суп", [new("Морква", 2, "шт")], ["Звари."], Author: "Галя");

    [Fact]
    public async Task The_same_submission_with_the_same_content_is_one_recipe()
    {
        var submission = Guid.NewGuid().ToString("N");
        var first = await _store.AddOwnRecipeAsync("a", Submitted, submission);

        // The same after cleaning, and twice at once.
        var again = await _store.AddOwnRecipeAsync("a", Submitted with { Name = " Суп\u0000 " }, submission);
        var both = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => _store.AddOwnRecipeAsync("a", Submitted, submission))));

        Assert.All([first, again, .. both], added => Assert.Equal(first, added));
        Assert.Single(await _store.GetOwnRecipesAsync("a"));

        // Another person's copy is another row.
        Assert.Null((await _store.AddOwnRecipeAsync("b", Submitted, submission)).Error);
        Assert.Single(await _store.GetOwnRecipesAsync("a"));
        Assert.Single(await _store.GetOwnRecipesAsync("b"));
    }

    [Fact]
    public async Task Parallel_first_saves_of_one_submission_make_one_recipe()
    {
        for (var i = 0; i < 10; i++)
        {
            var submission = Guid.NewGuid().ToString("N");

            var results = await Task.WhenAll(Enumerable.Range(0, 2)
                .Select(_ => Task.Run(() => _store.AddOwnRecipeAsync("a", new("x"), submission))));

            Assert.Equal(results[0], results[1]);
            Assert.Null(results[0].Error);
        }

        Assert.Equal(10, (await _store.GetOwnRecipesAsync("a")).Count);
    }

    [Fact]
    public async Task Other_content_under_the_same_submission_never_overwrites()
    {
        var submission = Guid.NewGuid().ToString("N");
        OwnRecipeDraft[] drafts =
        [
            Submitted, Submitted with { Name = "Борщ" }, Submitted with { Author = null }, Submitted with { Servings = 2 },
            Submitted with { TotalMinutes = 2 }, Submitted with { SourceUrl = "https://example.com" },
            Submitted with { Ingredients = [new("Морква", 3, "шт")] }, Submitted with { Steps = ["Спечи."] }
        ];
        var ids = new List<string>();
        foreach (var draft in drafts)
        {
            ids.Add((await _store.AddOwnRecipeAsync("a", draft, submission)).Id!);
        }

        Assert.Equal(drafts.Length, ids.Distinct().Count());
        var stored = (await _store.GetOwnRecipesAsync("a")).ToDictionary(recipe => recipe.Id);
        Assert.Equal(drafts.Length, stored.Count);
        Assert.Equal(("Суп", "Галя", "Звари."), (stored[ids[0]].Name, stored[ids[0]].Author, stored[ids[0]].Steps.Single()));
        Assert.Equal("Борщ", stored[ids[1]].Name);
    }

    [Fact]
    public async Task At_the_limit_an_unchanged_repeat_works_and_a_changed_one_is_refused()
    {
        var submission = Guid.NewGuid().ToString("N");
        var first = await _store.AddOwnRecipeAsync("a", Submitted, submission);
        for (var i = 1; i < 200; i++)
        {
            await AddAsync("a", $"r{i}");
        }

        Assert.Equal(first, await _store.AddOwnRecipeAsync("a", Submitted, submission));
        Assert.Equal(OwnRecipeError.TooManyRecipes, (await _store.AddOwnRecipeAsync("a", Submitted with { Name = "Інший" }, submission)).Error);
        Assert.Equal(200, (await _store.GetOwnRecipesAsync("a")).Count);
        Assert.StartsWith("own-", (await _store.AddOwnRecipeAsync("b", Submitted, "../x")).Id);
        Assert.DoesNotContain("..", (await _store.GetOwnRecipesAsync("b")).Single().Id);
    }

    [Fact]
    public async Task Deleting_leaves_no_rows_and_no_empty_list_day()
    {
        var id = await AddAsync("a");
        var shared = Day.AddDays(1);
        await _store.AddToPlanAsync("a", id);
        await _store.SaveRecipeAsync("a", id);
        await _store.SetCalendarEntryAsync("a", Day, Meal.Dinner, id, 2);
        await _store.SetCalendarEntryAsync("a", shared, Meal.Lunch, id, 2);
        await _store.SetCalendarEntryAsync("a", shared, Meal.Lunch, "plov", 2);
        await _store.AddListDayAsync("a", Day);
        await _store.AddListDayAsync("a", shared);

        Assert.False(await _store.DeleteOwnRecipeAsync("b", id));
        Assert.NotNull(await _store.GetOwnRecipeAsync("a", id));
        Assert.Null(await _store.GetOwnRecipeAsync("b", id));
        Assert.True(await _store.DeleteOwnRecipeAsync("a", id));
        Assert.False(await _store.DeleteOwnRecipeAsync("a", id));

        await using var db = _database.CreateDbContext();
        Assert.Empty(await db.OwnRecipes.ToListAsync());
        Assert.Empty(await db.PlanItems.ToListAsync());
        Assert.Empty(await db.SavedRecipes.ToListAsync());
        Assert.Equal("plov", Assert.Single(await db.CalendarEntries.ToListAsync()).RecipeId);
        Assert.Equal(shared, Assert.Single(await db.ListDays.ToListAsync()).Date);
    }

    [Fact]
    public async Task A_deleted_or_foreign_own_recipe_is_not_added_anywhere()
    {
        var id = await AddAsync("a");
        Assert.False(await _store.AddToPlanAsync("b", id));
        Assert.True(await _store.AddToPlanAsync("a", id));
        Assert.True(await _store.AddToPlanAsync("a", id));
        Assert.True(await _store.SaveRecipeAsync("a", id));
        Assert.True(await _store.SaveRecipeAsync("a", id));
        Assert.True(await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, id, 2));
        Assert.True(await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, id, 5));
        await using (var before = _database.CreateDbContext())
        {
            Assert.Equal(5, Assert.Single(await before.CalendarEntries.ToListAsync()).Servings);
        }

        await _store.DeleteOwnRecipeAsync("a", id);
        Assert.False(await _store.AddToPlanAsync("a", id));
        Assert.False(await _store.SaveRecipeAsync("a", id));
        Assert.False(await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, id, 2));

        await using var db = _database.CreateDbContext();
        Assert.Empty(await db.PlanItems.ToListAsync());
        Assert.Empty(await db.SavedRecipes.ToListAsync());
        Assert.Empty(await db.CalendarEntries.ToListAsync());
    }

    [Fact]
    public async Task Adding_while_deleting_leaves_no_orphan_row()
    {
        for (var i = 0; i < 20; i++)
        {
            var id = await AddAsync("a", $"r{i}");
            await Task.WhenAll(
                Task.Run(() => _store.DeleteOwnRecipeAsync("a", id)),
                Task.Run(() => _store.AddToPlanAsync("a", id)),
                Task.Run(() => _store.SaveRecipeAsync("a", id)),
                Task.Run(() => _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, id, 2)));
        }

        await using var db = _database.CreateDbContext();
        Assert.Empty(await db.PlanItems.ToListAsync());
        Assert.Empty(await db.SavedRecipes.ToListAsync());
        Assert.Empty(await db.CalendarEntries.ToListAsync());
    }

    [Fact]
    public async Task An_own_dish_keeps_its_day_listed_and_deleting_it_leaves_no_day_to_an_unknown_one()
    {
        var id = await AddAsync("a");
        await _store.SetCalendarEntryAsync("a", Day, Meal.Breakfast, "gone", 1);
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, id, 1);
        await _store.SetCalendarEntryAsync("a", Day, Meal.Dinner, "plov", 1);
        await _store.AddListDayAsync("a", Day);

        // The own id need not be among the given ones: the store sees the recipe itself.
        await _store.RemoveCalendarEntryAsync("a", Day, Meal.Dinner, "plov", ["plov"]);
        Assert.Equal(new[] { Day }, await _store.GetListDaysAsync("a"));
        await _store.DeleteOwnRecipeAsync("a", id, ["plov"]);
        Assert.Empty(await _store.GetListDaysAsync("a"));
        Assert.Equal("gone", Assert.Single(await _store.GetCalendarAsync("a", Day, Day)).RecipeId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_library_that_does_not_load_keeps_the_ticks(bool catalogueFails)
    {
        var id = await AddAsync("a");
        await _store.AddToPlanAsync("a", id);
        await _store.SetTickAsync("a", new("Морква", 2, "шт"));
        if (!catalogueFails)
        {
            await using var db = _database.CreateDbContext();
            await db.OwnRecipes.ExecuteUpdateAsync(set => set.SetProperty(own => own.IngredientsJson, "broken"));
        }

        await _store.ForgetStaleTicksAsync("a", new RecipeLibrary(new Catalogue(catalogueFails), _store), NullLogger.Instance);

        Assert.Single(await _store.GetTicksAsync("a"));
    }

    [Fact]
    public async Task An_older_sqlite_file_keeps_its_data_and_gets_the_table()
    {
        using (var db = _database.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("DROP TABLE \"OwnRecipes\"");
        }

        await _store.AddToPlanAsync("a", "plov");
        using var services = new ServiceCollection()
            .AddSingleton<IDbContextFactory<AppDbContext>>(_database).BuildServiceProvider();

        services.InitializeDatabase();
        await AddAsync("a");
        services.InitializeDatabase();

        Assert.Single(await _store.GetOwnRecipesAsync("a"));
        Assert.Equal(new[] { "plov" }, await _store.GetPlanAsync("a"));
    }

    private async Task<string> VersionAsync(string user, string id) => (await _store.GetOwnRecipeAsync(user, id))!.Version;

    private static OwnRecipeDraft Changed => new(" Борщ\n", [new(" Буряк ", 3, "шт")], ["Навари.", " "],
        "https://example.com/b", "Оля", 4, 90);

    [Fact]
    public async Task An_update_replaces_the_content_and_keeps_the_id_and_the_place_in_the_list()
    {
        var first = await AddAsync("a", "Перший");
        var second = await AddAsync("a", "Другий");
        DateTime created;
        await using (var db = _database.CreateDbContext())
        {
            created = (await db.OwnRecipes.SingleAsync(own => own.Id == first)).CreatedAt;
        }

        var version = await VersionAsync("a", first);

        Assert.Equal(new OwnRecipeUpdated(OwnRecipeUpdate.Saved), await _store.UpdateOwnRecipeAsync("a", first, Changed, version));

        var recipe = (await _store.GetOwnRecipeAsync("a", first))!;
        Assert.Equal(("Борщ", "https://example.com/b", "Оля", (int?)4, (int?)90),
            (recipe.Name, recipe.SourceUrl, recipe.Author, recipe.Servings, recipe.TotalMinutes));
        Assert.Equal("Буряк", Assert.Single(recipe.Ingredients).Name);
        Assert.Equal(new[] { "Навари." }, recipe.Steps);
        Assert.NotEqual(version, recipe.Version);
        Assert.Equal(new[] { first, second }, (await _store.GetOwnRecipesAsync("a")).Select(own => own.Id));
        await using var after = _database.CreateDbContext();
        Assert.Equal(created, (await after.OwnRecipes.SingleAsync(own => own.Id == first)).CreatedAt);
    }

    [Theory]
    [MemberData(nameof(Borders))]
    public async Task An_update_has_the_limits_of_an_add(OwnRecipeDraft draft, OwnRecipeError? error)
    {
        var id = await AddAsync("a");
        var version = await VersionAsync("a", id);

        var updated = await _store.UpdateOwnRecipeAsync("a", id, draft, version);

        Assert.Equal(error, updated.Error);
        Assert.Equal(error != null, version == await VersionAsync("a", id));
    }

    [Fact]
    public async Task An_update_from_an_old_version_writes_nothing_unless_it_is_stored_already()
    {
        var id = await AddAsync("a");
        var old = await VersionAsync("a", id);
        Assert.Null((await _store.UpdateOwnRecipeAsync("a", id, Changed, old)).Error);
        var current = await VersionAsync("a", id);

        Assert.Equal(OwnRecipeUpdate.ChangedMeanwhile, (await _store.UpdateOwnRecipeAsync("a", id, new("Інший"), old)).Outcome);
        Assert.Equal(current, await VersionAsync("a", id));
        // The same send again: its reply may have been lost.
        Assert.Equal(new OwnRecipeUpdated(OwnRecipeUpdate.Saved), await _store.UpdateOwnRecipeAsync("a", id, Changed, old));
        Assert.Equal(current, await VersionAsync("a", id));
    }

    [Fact]
    public async Task Of_two_updates_from_one_version_only_one_is_written()
    {
        var id = await AddAsync("a");
        for (var round = 0; round < 10; round++)
        {
            var version = await VersionAsync("a", id);
            var names = new[] { $"x{round}", $"y{round}" };

            var results = await Task.WhenAll(names.Select(name => Task.Run(() => _store.UpdateOwnRecipeAsync("a", id, new(name), version))));

            Assert.Single(results, result => result.Outcome == OwnRecipeUpdate.Saved);
            Assert.Single(results, result => result.Outcome == OwnRecipeUpdate.ChangedMeanwhile);
            Assert.Equal(names[results[0].Outcome == OwnRecipeUpdate.Saved ? 0 : 1], (await _store.GetOwnRecipeAsync("a", id))!.Name);
        }
    }

    [Fact]
    public async Task Only_the_owner_updates_and_a_deleted_recipe_does_not_come_back()
    {
        var id = await AddAsync("a");
        var version = await VersionAsync("a", id);

        Assert.Equal(OwnRecipeUpdate.NotFound, (await _store.UpdateOwnRecipeAsync("b", id, Changed, version)).Outcome);
        Assert.Equal(version, await VersionAsync("a", id));
        Assert.Empty(await _store.GetOwnRecipesAsync("b"));
        await _store.DeleteOwnRecipeAsync("a", id);
        Assert.Equal(OwnRecipeUpdate.NotFound, (await _store.UpdateOwnRecipeAsync("a", id, Changed, version)).Outcome);
        Assert.Empty(await _store.GetOwnRecipesAsync("a"));
    }

    [Fact]
    public async Task An_update_works_at_the_limit_of_recipes()
    {
        var id = await AddAsync("a");
        for (var i = 1; i < UserStore.MaxOwnRecipes; i++)
        {
            await AddAsync("a", $"r{i}");
        }

        Assert.Null((await _store.UpdateOwnRecipeAsync("a", id, Changed, await VersionAsync("a", id))).Error);
        Assert.Equal(UserStore.MaxOwnRecipes, (await _store.GetOwnRecipesAsync("a")).Count);
    }

    [Fact]
    public async Task The_first_add_sent_again_after_an_edit_does_not_undo_it()
    {
        var submission = Guid.NewGuid().ToString("N");
        var id = (await _store.AddOwnRecipeAsync("a", Submitted, submission)).Id!;
        Assert.Null((await _store.UpdateOwnRecipeAsync("a", id, Changed, await VersionAsync("a", id))).Error);

        Assert.Equal(new OwnRecipeAdded(id), await _store.AddOwnRecipeAsync("a", Submitted, submission));

        Assert.Equal("Борщ", Assert.Single(await _store.GetOwnRecipesAsync("a")).Name);
    }

    [Fact]
    public async Task A_database_that_does_not_answer_is_asked_once()
    {
        var dead = new Contexts(() => new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x").Options));

        await Assert.ThrowsAnyAsync<Exception>(() => new UserStore(dead).DeleteOwnRecipeAsync("a", "own-1"));

        Assert.Equal(1, dead.Asked);
    }

    [Theory]
    [InlineData("40001")]
    [InlineData("40P01")]
    public async Task A_write_conflict_is_tried_again(string state)
    {
        var id = await AddAsync("a");
        var contexts = new Contexts(_database.CreateDbContext) { Conflicts = 2, State = state };

        Assert.True(await new UserStore(contexts).DeleteOwnRecipeAsync("a", id));
        Assert.Equal(3, contexts.Asked);
    }

    [Fact]
    public async Task A_write_conflict_that_stays_is_given_up()
    {
        var contexts = new Contexts(_database.CreateDbContext) { Conflicts = 1000, State = "40001" };

        await Assert.ThrowsAsync<PostgresException>(() => new UserStore(contexts).DeleteOwnRecipeAsync("a", "own-1"));

        Assert.InRange(contexts.Asked, 2, 8);
    }

    /// <summary>Counts the contexts asked for; the first <see cref="Conflicts"/> fail as PostgreSQL would.</summary>
    private sealed class Contexts(Func<AppDbContext> create) : IDbContextFactory<AppDbContext>
    {
        public int Asked { get; private set; }
        public int Conflicts { get; init; }
        public string State { get; init; } = "";

        public AppDbContext CreateDbContext() =>
            ++Asked <= Conflicts ? throw new PostgresException("conflict", "ERROR", "ERROR", State) : create();
    }

    private sealed class Catalogue(bool fails) : IRecipeProvider
    {
        public Task<IReadOnlyList<Recipe>> GetRecipesAsync() =>
            fails ? throw new InvalidOperationException("broken") : Task.FromResult<IReadOnlyList<Recipe>>([]);
    }
}

/// <summary>Own recipes through the routes and the pages: the owner and someone else.</summary>
public sealed class OwnRecipeAccessTests : IDisposable
{
    private const string Password = "Test-password-1";
    private const string Name = "Секретний суп бабусі";
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"own-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _app;

    public OwnRecipeAccessTests() => _app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database:Path", _path);
        builder.UseSetting("SilpoMcp:UseStub", "true");
        builder.UseSetting("RateLimits:AuthPerMinute", "100");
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

    private async Task<HttpClient> SignUpAsync(string email)
    {
        var client = _app.CreateClient();
        var credentials = new { email, password = Password };
        await client.PostAsJsonAsync("/api/auth/register", credentials);
        var tokens = await JsonAsync(await client.PostAsJsonAsync("/api/auth/login", credentials));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("accessToken").GetString());
        return client;
    }

    // A browser with the website cookie of an account that exists already.
    private async Task<HttpClient> BrowserAsync(string email)
    {
        var client = _app.CreateClient();
        var form = await client.GetStringAsync("/login");
        await client.PostAsync("/account/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["email"] = email,
            ["password"] = Password,
            ["returnUrl"] = "/",
            ["__RequestVerificationToken"] = Regex.Match(form, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value
        }));
        return client;
    }

    private static async Task<string> PageAsync(HttpClient client, string url) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(url));

    private static async Task<string> CreateAsync(HttpClient client, string name = Name, string ingredient = "Лемінці")
    {
        var response = await client.PostAsJsonAsync("/api/own-recipes",
            new { name, ingredients = new[] { new { name = ingredient, quantity = 3, unit = "шт" } }, steps = new[] { "Таємний крок." } });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        Assert.Equal($"/api/recipes/{id}", response.Headers.Location!.ToString());
        return id;
    }

    private static async Task<string[]> IdsAsync(HttpClient client, string url) =>
        (await JsonAsync(await client.GetAsync(url))).GetProperty("recipeIds").EnumerateArray().Select(id => id.GetString()!).ToArray();

    private static async Task<string[]> CalendarAsync(HttpClient client) =>
        (await JsonAsync(await client.GetAsync("/api/calendar?from=2026-12-28&to=2027-01-27"))).GetProperty("entries").EnumerateArray()
            .Select(entry => $"{entry.GetProperty("date").GetString()} {entry.GetProperty("meal").GetString()} {entry.GetProperty("recipeId").GetString()}").ToArray();

    private static async Task<string[]> ItemsAsync(HttpClient client) =>
        (await JsonAsync(await client.GetAsync("/api/shopping-list"))).GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("name").GetString()!).ToArray();

    private static async Task DoneAsync(Task<HttpResponseMessage> response) =>
        Assert.Equal(HttpStatusCode.NoContent, (await response).StatusCode);

    [Fact]
    public async Task The_pages_of_own_recipes_are_for_their_owner_only()
    {
        var owner = await SignUpAsync("a@example.com");
        var id = await CreateAsync(owner);
        await SignUpAsync("b@example.com");

        var guest = await _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }).GetAsync("/recipes/new");
        Assert.Equal(HttpStatusCode.Redirect, guest.StatusCode);
        Assert.Contains("/login?ReturnUrl=%2Frecipes%2Fnew", guest.Headers.Location!.ToString());

        var mine = await BrowserAsync("a@example.com");
        Assert.Contains("Зберегти рецепт", await PageAsync(mine, "/recipes/new"));
        Assert.Contains(Name, await PageAsync(mine, "/saved"));

        var theirs = await BrowserAsync("b@example.com");
        var saved = await PageAsync(theirs, "/saved");
        Assert.Contains("Своїх рецептів ще немає.", saved);
        Assert.DoesNotContain(Name, saved);
        Assert.DoesNotContain(Name, await PageAsync(theirs, $"/?recipe={id}"));
    }

    [Fact]
    public async Task The_edit_page_answers_the_same_for_a_missing_recipe_and_another_persons_one()
    {
        var owner = await SignUpAsync("a@example.com");
        var id = await CreateAsync(owner);
        await SignUpAsync("b@example.com");

        var guest = await _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }).GetAsync($"/recipes/{id}/edit");
        Assert.Equal(HttpStatusCode.Redirect, guest.StatusCode);
        Assert.Contains("/login?ReturnUrl=", guest.Headers.Location!.ToString());

        Assert.Contains(Name, await PageAsync(await BrowserAsync("a@example.com"), $"/recipes/{id}/edit"));

        var theirs = await BrowserAsync("b@example.com");
        foreach (var url in new[] { $"/recipes/{id}/edit", "/recipes/own-00000000000000000000000000000000/edit", "/recipes/plov-pork/edit" })
        {
            var response = await theirs.GetAsync(url);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            Assert.Contains("Такої сторінки немає", page);
            Assert.DoesNotContain(Name, page);
        }
    }

    [Fact]
    public async Task The_owner_reads_plans_and_shops_an_own_recipe_and_its_ticks_survive_the_cleanups()
    {
        var owner = await SignUpAsync("a@example.com");
        var id = await CreateAsync(owner);
        var other = await CreateAsync(owner, "Другий", "Інше");

        var listed = (await JsonAsync(await owner.GetAsync("/api/recipes"))).EnumerateArray().ToList();
        Assert.True(listed.Single(recipe => recipe.GetProperty("id").GetString() == id).GetProperty("isOwn").GetBoolean());
        Assert.False(listed.Single(recipe => recipe.GetProperty("id").GetString() == "plov-pork").GetProperty("isOwn").GetBoolean());
        var recipe = await JsonAsync(await owner.GetAsync($"/api/recipes/{id}"));
        Assert.True(recipe.GetProperty("isOwn").GetBoolean());
        Assert.Equal(1, recipe.GetProperty("steps").GetArrayLength());

        await DoneAsync(owner.PutAsync($"/api/plan/{id}", null));
        await DoneAsync(owner.PutAsync($"/api/saved/{id}", null));
        await DoneAsync(owner.PutAsync("/api/plan/plov-pork", null));
        await DoneAsync(owner.PutAsJsonAsync($"/api/calendar/2026-12-31/lunch/{id}", new { servings = 2 }));
        await DoneAsync(owner.PutAsJsonAsync("/api/calendar/2026-12-31/dinner/plov-pork", new { servings = 2 }));
        await DoneAsync(owner.PutAsync("/api/list-days/2026-12-31", null));
        Assert.Equal(new[] { id }, await IdsAsync(owner, "/api/saved"));
        Assert.Contains(id, await IdsAsync(owner, "/api/plan"));
        Assert.Contains($"2026-12-31 lunch {id}", await CalendarAsync(owner));
        Assert.Contains("Лемінці", await ItemsAsync(owner));

        var store = _app.Services.GetRequiredService<UserStore>();
        var user = (await _app.Services.CreateScope().ServiceProvider.GetRequiredService<UserManager<IdentityUser>>()
            .FindByEmailAsync("a@example.com"))!.Id;
        var line = new Ingredient("Лемінці", 3, "шт");
        // Twice needed: in the plan and on the listed day.
        line.Quantity = 6;
        await store.SetTickAsync(user, line);
        async Task TickedAsync() => Assert.True(UserStore.IsTicked(await store.GetTicksAsync(user), line));

        await DoneAsync(owner.PostAsJsonAsync($"/api/calendar/2026-12-31/lunch/{id}/move", new { date = "2027-01-01", meal = "lunch" }));
        await TickedAsync();
        await DoneAsync(owner.PutAsync("/api/list-days/2027-01-01", null));
        var week = await JsonAsync(await owner.PostAsJsonAsync("/api/calendar/weeks/2027-01-01/move", new { date = "2027-01-08" }));
        Assert.Contains(week.GetProperty("moved").EnumerateArray(), entry => entry.GetProperty("recipeId").GetString() == id);
        await TickedAsync();
        await DoneAsync(owner.PutAsync("/api/list-days/2027-01-08", null));
        await DoneAsync(owner.DeleteAsync("/api/plan/plov-pork"));
        await TickedAsync();
        await DoneAsync(owner.DeleteAsync("/api/calendar/2027-01-07/dinner/plov-pork"));
        await TickedAsync();
        await DoneAsync(owner.DeleteAsync($"/api/own-recipes/{other}"));
        await TickedAsync();

        var browser = await BrowserAsync("a@example.com");
        var home = await PageAsync(browser, "/?q=" + Uri.EscapeDataString("Секретний"));
        Assert.Contains(Name, home);
        Assert.Contains(Name, await PageAsync(browser, "/saved"));
        Assert.Contains(Name, await PageAsync(browser, "/calendar?week=2027-01-08"));
        Assert.Equal(1, (await JsonAsync(await browser.GetAsync($"/api/recipes/{id}"))).GetProperty("steps").GetArrayLength());
        await TickedAsync();

        // The list day first, so that the last cleanup still has the plan to keep.
        await DoneAsync(owner.DeleteAsync("/api/list-days/2027-01-08"));
        Assert.Contains("Лемінці", await ItemsAsync(owner));
        await TickedAsync();

        await DoneAsync(owner.DeleteAsync($"/api/own-recipes/{id}"));
        Assert.Empty(await IdsAsync(owner, "/api/plan"));
        Assert.Empty(await IdsAsync(owner, "/api/saved"));
        Assert.Empty(await CalendarAsync(owner));
        Assert.Empty(await store.GetTicksAsync(user));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/recipes/{id}")).StatusCode);
    }

    [Fact]
    public async Task No_one_else_sees_or_touches_an_own_recipe()
    {
        var owner = await SignUpAsync("a@example.com");
        var id = await CreateAsync(owner);
        await DoneAsync(owner.PutAsync($"/api/plan/{id}", null));
        await DoneAsync(owner.PutAsync($"/api/saved/{id}", null));
        await DoneAsync(owner.PutAsJsonAsync($"/api/calendar/2026-12-31/lunch/{id}", new { servings = 2 }));
        await DoneAsync(owner.PutAsync("/api/list-days/2026-12-31", null));
        var other = await SignUpAsync("b@example.com");

        foreach (var client in new[] { other, _app.CreateClient() })
        {
            Assert.DoesNotContain(Name, (await JsonAsync(await client.GetAsync("/api/recipes"))).ToString());
            Assert.DoesNotContain(id, (await JsonAsync(await client.GetAsync("/api/recipes"))).ToString());
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/recipes/{id}")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsync($"/api/plan/{id}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsync($"/api/saved/{id}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await other.PutAsJsonAsync($"/api/calendar/2026-12-31/lunch/{id}", new { servings = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await other.PostAsJsonAsync($"/api/calendar/2026-12-31/lunch/{id}/move", new { date = "2027-01-01", meal = "lunch" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await other.PostAsJsonAsync("/api/calendar/weeks/2026-12-31/move", new { date = "2027-01-08" })).StatusCode);
        await DoneAsync(other.DeleteAsync($"/api/plan/{id}"));
        await DoneAsync(other.DeleteAsync($"/api/saved/{id}"));
        await DoneAsync(other.DeleteAsync($"/api/calendar/2026-12-31/lunch/{id}"));
        await DoneAsync(other.DeleteAsync("/api/list-days/2026-12-31"));
        await DoneAsync(other.DeleteAsync($"/api/own-recipes/{id}"));
        Assert.Empty(await IdsAsync(other, "/api/plan"));
        Assert.Empty(await IdsAsync(other, "/api/saved"));
        Assert.Empty(await CalendarAsync(other));
        Assert.Empty(await ItemsAsync(other));

        var browser = await BrowserAsync("b@example.com");
        foreach (var url in new[] { "/", $"/?recipe={id}", "/saved", "/calendar?week=2026-12-31", "/menus" })
        {
            var html = await PageAsync(browser, url);
            Assert.DoesNotContain(Name, html);
            Assert.DoesNotContain("Таємний крок", html);
            var guest = await _app.CreateClient().GetStringAsync(url);
            Assert.DoesNotContain(Name, WebUtility.HtmlDecode(guest));
        }

        // The catalogue is shared by the whole process: nothing personal went into it.
        Assert.DoesNotContain(await _app.Services.GetRequiredService<IRecipeProvider>().GetRecipesAsync(), recipe => recipe.IsOwn);
        Assert.Equal(new[] { id }, await IdsAsync(owner, "/api/plan"));
        Assert.Equal(new[] { id }, await IdsAsync(owner, "/api/saved"));
        Assert.Equal(new[] { $"2026-12-31 lunch {id}" }, await CalendarAsync(owner));
        Assert.Single((await JsonAsync(await owner.GetAsync("/api/list-days"))).GetProperty("dates").EnumerateArray());
    }

    private static async Task<string> VersionAsync(HttpClient client, string id) =>
        (await JsonAsync(await client.GetAsync($"/api/recipes/{id}"))).GetProperty("version").GetString()!;

    private static object Edit(string? version, string ingredient, int quantity = 3, string name = Name) =>
        new { name, ingredients = new[] { new { name = ingredient, quantity, unit = "шт" } }, steps = new[] { "Новий крок." }, version };

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty(code, out _));
    }

    [Fact]
    public async Task The_owner_edits_an_own_recipe_and_its_places_stay_while_stale_ticks_go()
    {
        var owner = await SignUpAsync("a@example.com");
        var id = await CreateAsync(owner);
        await DoneAsync(owner.PutAsync($"/api/plan/{id}", null));
        await DoneAsync(owner.PutAsync($"/api/saved/{id}", null));
        await DoneAsync(owner.PutAsJsonAsync($"/api/calendar/2026-12-31/lunch/{id}", new { servings = 2 }));
        await DoneAsync(owner.PutAsync("/api/list-days/2026-12-31", null));
        var store = _app.Services.GetRequiredService<UserStore>();
        var user = (await _app.Services.CreateScope().ServiceProvider.GetRequiredService<UserManager<IdentityUser>>()
            .FindByEmailAsync("a@example.com"))!.Id;
        await store.SetTickAsync(user, new Ingredient("Лемінці", 6, "шт"));
        var version = await VersionAsync(owner, id);
        Assert.False((await JsonAsync(await owner.GetAsync("/api/recipes/plov-pork"))).TryGetProperty("version", out _));

        await DoneAsync(owner.PutAsJsonAsync($"/api/own-recipes/{id}", Edit(version, "Буряк", 2)));

        Assert.Equal(new[] { "Буряк" }, await ItemsAsync(owner));
        Assert.Empty(await store.GetTicksAsync(user));
        Assert.Equal(new[] { id }, await IdsAsync(owner, "/api/plan"));
        Assert.Equal(new[] { id }, await IdsAsync(owner, "/api/saved"));
        Assert.Equal(new[] { $"2026-12-31 lunch {id}" }, await CalendarAsync(owner));
        Assert.NotEqual(version, await VersionAsync(owner, id));
        await DoneAsync(owner.PutAsJsonAsync($"/api/own-recipes/{id}", Edit(version, "Буряк", 2)));
        await RefusedAsync(await owner.PutAsJsonAsync($"/api/own-recipes/{id}", Edit(version, "Інше")),
            HttpStatusCode.Conflict, "ChangedMeanwhile");
        await RefusedAsync(await owner.PutAsJsonAsync($"/api/own-recipes/{id}", Edit(null, "Інше")),
            HttpStatusCode.Conflict, "ChangedMeanwhile");
        await RefusedAsync(await owner.PutAsJsonAsync($"/api/own-recipes/{id}", Edit(version, "Інше", name: "")),
            HttpStatusCode.BadRequest, "InvalidName");
        Assert.Equal(new[] { "Буряк" }, await ItemsAsync(owner));
    }

    [Fact]
    public async Task Someone_elses_recipe_cannot_be_edited_and_looks_missing()
    {
        var owner = await SignUpAsync("a@example.com");
        var id = await CreateAsync(owner);
        var version = await VersionAsync(owner, id);
        var other = await SignUpAsync("b@example.com");

        var theirs = await other.PutAsJsonAsync($"/api/own-recipes/{id}", Edit(version, "Інше"));
        var missing = await other.PutAsJsonAsync("/api/own-recipes/own-1", Edit(version, "Інше"));
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (theirs.StatusCode, missing.StatusCode));
        Assert.Equal(await missing.Content.ReadAsStringAsync(), await theirs.Content.ReadAsStringAsync());
        var guest = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PutAsJsonAsync($"/api/own-recipes/{id}", Edit(version, "Інше"))).StatusCode);
        Assert.Equal(version, await VersionAsync(owner, id));
    }

    [Fact]
    public async Task A_repeated_send_with_one_submission_id_is_one_recipe()
    {
        var owner = await SignUpAsync("a@example.com");
        async Task<string> PostAsync(object body) =>
            (await (await owner.PostAsJsonAsync("/api/own-recipes", body)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var submitted = new { name = Name, submissionId = "0123456789abcdef0123456789abcdef" };

        var first = await PostAsync(submitted);
        Assert.Equal(first, await PostAsync(submitted));
        Assert.Single((await JsonAsync(await owner.GetAsync("/api/recipes"))).EnumerateArray(), recipe => recipe.GetProperty("isOwn").GetBoolean());

        Assert.NotEqual(await PostAsync(new { name = Name }), await PostAsync(new { name = Name }));
        Assert.Equal(3, (await JsonAsync(await owner.GetAsync("/api/recipes"))).EnumerateArray().Count(recipe => recipe.GetProperty("isOwn").GetBoolean()));
    }

    [Fact]
    public async Task Refusals_name_the_limit_and_need_a_valid_sign_in()
    {
        var owner = await SignUpAsync("a@example.com");
        var invalid = await owner.PostAsJsonAsync("/api/own-recipes", new { name = "a", servings = 101 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.True((await invalid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("InvalidServings", out _));
        var nameless = await owner.PostAsJsonAsync("/api/own-recipes", new { });
        Assert.Equal(HttpStatusCode.BadRequest, nameless.StatusCode);

        var guest = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostAsJsonAsync("/api/own-recipes", new { name = "a" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.DeleteAsync("/api/own-recipes/own-1")).StatusCode);
        guest.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "invalid");
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync("/api/recipes")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync("/api/recipes/own-1")).StatusCode);
    }

    private async Task BreakOwnRecipesAsync()
    {
        await using var db = await _app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        await db.OwnRecipes.ExecuteUpdateAsync(set => set.SetProperty(own => own.IngredientsJson, "broken"));
    }

    [Fact]
    public async Task Answers_that_depend_on_the_person_are_not_to_be_stored()
    {
        var owner = await SignUpAsync("a@example.com");
        var id = await CreateAsync(owner);
        var guest = _app.CreateClient();

        foreach (var (client, url) in new[] { (owner, "/api/recipes"), (owner, $"/api/recipes/{id}"), (owner, "/api/recipes/plov-pork"),
            (guest, "/api/recipes"), (guest, "/api/recipes/plov-pork"), (guest, $"/api/recipes/{id}") })
        {
            Assert.True((await client.GetAsync(url)).Headers.CacheControl?.NoStore, url);
        }
    }

    [Fact]
    public async Task A_catalogue_recipe_is_added_when_own_recipes_cannot_be_read()
    {
        var owner = await SignUpAsync("a@example.com");
        await CreateAsync(owner);
        await BreakOwnRecipesAsync();

        await DoneAsync(owner.PutAsync("/api/plan/plov-pork", null));
        await DoneAsync(owner.PutAsync("/api/saved/plov-pork", null));
        await DoneAsync(owner.PutAsJsonAsync("/api/calendar/2026-12-31/lunch/plov-pork", new { servings = 2 }));
    }

    [Fact]
    public async Task A_week_is_not_moved_when_the_answer_cannot_be_made()
    {
        var owner = await SignUpAsync("a@example.com");
        await CreateAsync(owner);
        await DoneAsync(owner.PutAsJsonAsync("/api/calendar/2026-12-31/lunch/plov-pork", new { servings = 2 }));
        await BreakOwnRecipesAsync();

        var response = await owner.PostAsJsonAsync("/api/calendar/weeks/2026-12-31/move", new { date = "2027-01-08" });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        await using var db = await _app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        Assert.Equal(new DateOnly(2026, 12, 31), Assert.Single(await db.CalendarEntries.ToListAsync()).Date);
    }

    [Fact]
    public async Task Deleting_the_account_removes_its_own_recipes()
    {
        var owner = await SignUpAsync("a@example.com");
        await CreateAsync(owner);
        await CreateAsync(await SignUpAsync("b@example.com"), "Чужий");

        await DoneAsync(owner.DeleteAsync("/api/account"));

        await using var db = await _app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        Assert.Equal("Чужий", Assert.Single(await db.OwnRecipes.ToListAsync()).Name);
    }

    [Fact]
    public async Task Own_recipes_that_do_not_load_leave_the_catalogue_and_say_so()
    {
        var owner = await SignUpAsync("a@example.com");
        var id = await CreateAsync(owner);
        await DoneAsync(owner.PutAsync($"/api/plan/{id}", null));
        await DoneAsync(owner.PutAsync("/api/plan/plov-pork", null));
        var browser = await BrowserAsync("a@example.com");
        Assert.DoesNotContain("твої рецепти", await PageAsync(browser, "/"));
        await BreakOwnRecipesAsync();

        var html = await PageAsync(browser, "/");

        Assert.Matches("role=\"alert\"[^>]*>Не вдалося завантажити твої рецепти", html);
        Assert.Contains("data-testid=\"recipe-card\"", html);
        Assert.DoesNotContain(Name, html);
        // The list panel does not show the half that loaded as if it were the whole list.
        Assert.Contains("Не вдалося завантажити план.", html);
        Assert.DoesNotContain("data-testid=\"shopping-list\"", html);
        Assert.DoesNotContain("Зібрати кошик у Сільпо", html);
    }
}
