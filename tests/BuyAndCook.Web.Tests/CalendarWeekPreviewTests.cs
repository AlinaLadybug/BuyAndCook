using System.Reflection;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Components.Pages;
using BuyAndCook.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BuyAndCook.Web.Tests;

/// <summary>
/// The preview of a week move when its read is answered late. The page is driven directly: the SQLite of a
/// running app answers before anything else can happen.
/// </summary>
public sealed class CalendarWeekPreviewTests : IDbContextFactory<AppDbContext>, IDisposable
{
    private static readonly DateOnly First = new(2027, 3, 1);
    private readonly TestDatabase _database = new();
    private readonly CalendarPage _page = new();
    private TaskCompletionSource? _gate;

    public AppDbContext CreateDbContext() => _database.CreateDbContext();

    // Only the first read after the gate is set waits.
    public async Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
    {
        var gate = _gate;
        _gate = null;
        if (gate != null)
        {
            await gate.Task;
        }

        return CreateDbContext();
    }

    public void Dispose() => _database.Dispose();

    public CalendarWeekPreviewTests()
    {
        using (var db = CreateDbContext())
        {
            db.Users.Add(new IdentityUser { Id = "a" });
            db.CalendarEntries.AddRange(
                new CalendarEntry { UserId = "a", Date = First, Meal = Meal.Lunch, RecipeId = "plov", Servings = 1 },
                new CalendarEntry { UserId = "a", Date = First.AddDays(7), Meal = Meal.Lunch, RecipeId = "soup", Servings = 1 });
            db.SaveChanges();
        }

        Set("UserData", new UserStore(this));
        Set("Logger", NullLogger<CalendarPage>.Instance);
        Set("_userId", "a");
        Set("_recipes", new[] { "plov", "soup" }.ToDictionary(id => id, id => new Recipe(id, new()) { Id = id }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_late_read_leaves_the_preview_of_a_dialog_opened_since(bool fails)
    {
        var gate = new TaskCompletionSource();
        _gate = gate;
        var late = ReadAsync(First);
        await ReadAsync(First.AddDays(7)); // another week, the same target

        Release(gate, fails);
        await late;

        Assert.Equal("soup", Assert.Single(Moving()!).RecipeId);
        Assert.Equal("", Get("_weekError"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_late_read_shows_nothing_after_the_dialog_closed(bool fails)
    {
        var gate = new TaskCompletionSource();
        _gate = gate;
        var late = ReadAsync(First);
        await (Task)Call("WeekClosedAsync");

        Release(gate, fails);
        await late;

        Assert.Null(Moving());
        Assert.Equal("", Get("_weekError"));
    }

    [Fact]
    public async Task An_own_recipe_added_since_the_page_was_loaded_keeps_its_day_listed()
    {
        var own = OwnRecipe.NewId();
        using (var db = CreateDbContext())
        {
            db.OwnRecipes.Add(new OwnRecipe
            {
                UserId = "a", Id = own, Name = "Мій суп", IngredientsJson = "[]", StepsJson = "[]", CreatedAt = DateTime.UtcNow
            });
            // Its place in the target week is taken, so it stays.
            db.CalendarEntries.AddRange(
                new CalendarEntry { UserId = "a", Date = First, Meal = Meal.Dinner, RecipeId = own, Servings = 1 },
                new CalendarEntry { UserId = "a", Date = First.AddDays(35), Meal = Meal.Dinner, RecipeId = own, Servings = 1 });
            db.ListDays.Add(new ListDay { UserId = "a", Date = First });
            db.SaveChanges();
        }

        await ReadAsync(First);

        Assert.Equal("plov", Assert.Single(Moving()!).RecipeId);
        var preview = Get("_preview")!;
        Assert.Empty((List<DateOnly>)preview.GetType().GetProperty("Unlisted")!.GetValue(preview)!);
    }

    private static void Release(TaskCompletionSource gate, bool fails)
    {
        if (fails)
        {
            gate.SetException(new InvalidOperationException("late"));
        }
        else
        {
            gate.SetResult();
        }
    }

    private Task ReadAsync(DateOnly from)
    {
        Set("_weekFrom", (DateOnly?)from);
        Set("_weekText", "2027-04-05");
        return (Task)Call("ReadPreviewAsync");
    }

    private List<CalendarEntry>? Moving() => Get("_preview") is { } preview
        ? (List<CalendarEntry>)preview.GetType().GetProperty("Moving")!.GetValue(preview)!
        : null;

    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private object Call(string method) => typeof(CalendarPage).GetMethod(method, Private)!.Invoke(_page, null)!;

    private object? Get(string field) => typeof(CalendarPage).GetField(field, Private)!.GetValue(_page);

    private void Set(string name, object? value)
    {
        if (typeof(CalendarPage).GetField(name, Private) is { } field)
        {
            field.SetValue(_page, value);
        }
        else
        {
            typeof(CalendarPage).GetProperty(name, Private)!.SetValue(_page, value);
        }
    }
}
