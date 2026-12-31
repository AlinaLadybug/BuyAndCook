using BuyAndCook.Application.Services;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Data;
using BuyAndCook.Web.Silpo;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace BuyAndCook.Web.Tests;

public sealed class UserDataTests : IDisposable
{
    private readonly TestDatabase _database = new();
    private readonly UserStore _store;

    public UserDataTests()
    {
        _store = new UserStore(_database);
        using var db = _database.CreateDbContext();
        db.Users.AddRange(new IdentityUser { Id = "a" }, new IdentityUser { Id = "b" });
        db.SaveChanges();
    }

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task Each_user_has_their_own_plan()
    {
        await _store.AddToPlanAsync("a", "plov");
        await _store.AddToPlanAsync("a", "plov");
        await _store.AddToPlanAsync("b", "borscht");
        await _store.RemoveFromPlanAsync("b", "plov");

        Assert.Equal(new[] { "plov" }, await _store.GetPlanAsync("a"));
        Assert.Equal(new[] { "borscht" }, await _store.GetPlanAsync("b"));
    }

    [Fact]
    public async Task Each_user_has_their_own_saved_recipes()
    {
        await _store.SaveRecipeAsync("a", "plov");
        await _store.SaveRecipeAsync("a", "plov");
        await _store.SaveRecipeAsync("b", "borscht");
        await _store.RemoveSavedAsync("b", "plov");
        await _store.RemoveSavedAsync("b", "plov");

        Assert.Equal(new[] { "plov" }, await _store.GetSavedAsync("a"));
        Assert.Equal(new[] { "borscht" }, await _store.GetSavedAsync("b"));
        Assert.Empty(await _store.GetPlanAsync("a"));
    }

    [Fact]
    public async Task The_same_save_or_removal_twice_at_once_succeeds()
    {
        var ids = Enumerable.Range(0, 50).Select(i => $"r{i}").ToList();
        Task TwiceAsync(Func<string, Task> write) =>
            Task.WhenAll(ids.SelectMany(id => new[] { Task.Run(() => write(id)), Task.Run(() => write(id)) }));

        await TwiceAsync(id => _store.SaveRecipeAsync("a", id));
        Assert.Equal(ids.Count, (await _store.GetSavedAsync("a")).Count);
        await TwiceAsync(id => _store.RemoveSavedAsync("a", id));
        Assert.Empty(await _store.GetSavedAsync("a"));
    }

    private static readonly DateOnly Day = new(2026, 12, 31);

    private async Task<string[]> CalendarAsync(string userId, DateOnly from, DateOnly to) =>
        (await _store.GetCalendarAsync(userId, from, to))
        .Select(entry => $"{entry.Date:MM-dd} {entry.Meal} {entry.RecipeId} {entry.Servings}").ToArray();

    [Fact]
    public async Task Each_user_has_their_own_calendar_and_a_second_write_updates_the_servings()
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 2);
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 20);
        await _store.SetCalendarEntryAsync("b", Day, Meal.Lunch, "plov", 1);
        await _store.RemoveCalendarEntryAsync("b", Day, Meal.Dinner, "plov");

        Assert.Equal(new[] { "12-31 Lunch plov 20" }, await CalendarAsync("a", Day, Day));
        Assert.Equal(new[] { "12-31 Lunch plov 1" }, await CalendarAsync("b", Day, Day));

        await _store.RemoveCalendarEntryAsync("b", Day, Meal.Lunch, "plov");
        await _store.RemoveCalendarEntryAsync("b", Day, Meal.Lunch, "plov");
        Assert.Empty(await CalendarAsync("b", Day, Day));
        Assert.Single(await CalendarAsync("a", Day, Day));
        Assert.Empty(await _store.GetPlanAsync("a"));
    }

    [Fact]
    public async Task The_calendar_range_is_inclusive_and_ordered_by_date_meal_and_recipe()
    {
        foreach (var (days, meal, recipe) in new[]
        {
            (2, Meal.Breakfast, "plov"), (1, Meal.Dinner, "plov"), (1, Meal.Lunch, "plov"), (1, Meal.Lunch, "borscht"),
            (1, Meal.Breakfast, "plov"), (0, Meal.Dinner, "plov"), (-1, Meal.Dinner, "plov"), (3, Meal.Breakfast, "plov")
        })
        {
            await _store.SetCalendarEntryAsync("a", Day.AddDays(days), meal, recipe, 1);
        }

        Assert.Equal(new[]
        {
            "12-31 Dinner plov 1", "01-01 Breakfast plov 1", "01-01 Lunch borscht 1", "01-01 Lunch plov 1",
            "01-01 Dinner plov 1", "01-02 Breakfast plov 1"
        }, await CalendarAsync("a", Day, Day.AddDays(2)));
    }

    [Fact]
    public async Task Changing_the_servings_never_brings_a_removed_dish_back()
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 2);

        Assert.True(await _store.UpdateCalendarServingsAsync("a", Day, Meal.Lunch, "plov", 3));
        Assert.False(await _store.UpdateCalendarServingsAsync("b", Day, Meal.Lunch, "plov", 5));
        Assert.Equal(new[] { "12-31 Lunch plov 3" }, await CalendarAsync("a", Day, Day));

        await _store.RemoveCalendarEntryAsync("a", Day, Meal.Lunch, "plov");

        Assert.False(await _store.UpdateCalendarServingsAsync("a", Day, Meal.Lunch, "plov", 4));
        Assert.Empty(await CalendarAsync("a", Day, Day));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(21)]
    public async Task Servings_outside_the_limits_are_refused(int servings)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", servings));
        Assert.Empty(await CalendarAsync("a", Day, Day));
    }

    [Fact]
    public async Task The_same_calendar_write_twice_at_once_succeeds()
    {
        var ids = Enumerable.Range(0, 50).Select(i => $"r{i}").ToList();

        await Task.WhenAll(ids.SelectMany(id => new[]
        {
            Task.Run(() => _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, id, 3)),
            Task.Run(() => _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, id, 3))
        }));

        var entries = await _store.GetCalendarAsync("a", Day, Day);
        Assert.Equal(ids.Count, entries.Count);
        Assert.All(entries, entry => Assert.Equal(3, entry.Servings));
    }

    [Fact]
    public async Task A_calendar_write_for_a_missing_account_still_fails() =>
        await Assert.ThrowsAsync<DbUpdateException>(() => _store.SetCalendarEntryAsync("nobody", Day, Meal.Lunch, "plov", 1));

    [Fact]
    public async Task Each_user_has_their_own_list_days_and_adding_twice_keeps_one()
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 2);
        await _store.SetCalendarEntryAsync("b", Day, Meal.Lunch, "borscht", 2);

        Assert.True(await _store.AddListDayAsync("a", Day));
        Assert.True(await _store.AddListDayAsync("a", Day));
        await _store.RemoveListDayAsync("b", Day);
        await _store.RemoveListDayAsync("b", Day);

        Assert.Equal(new[] { Day }, await _store.GetListDaysAsync("a"));
        Assert.Empty(await _store.GetListDaysAsync("b"));
        Assert.Equal(new[] { "plov" }, (await _store.GetToBuyAsync("a")).RecipeIds);
        Assert.Empty((await _store.GetToBuyAsync("b")).RecipeIds);
    }

    [Fact]
    public async Task The_same_day_added_or_removed_twice_at_once_succeeds()
    {
        var days = Enumerable.Range(0, 50).Select(i => Day.AddDays(i)).ToList();
        foreach (var day in days)
        {
            await _store.SetCalendarEntryAsync("a", day, Meal.Lunch, "plov", 1);
        }

        await Task.WhenAll(days.SelectMany(day => new[] { Task.Run(() => _store.AddListDayAsync("a", day)), Task.Run(() => _store.AddListDayAsync("a", day)) }));
        Assert.Equal(days, await _store.GetListDaysAsync("a"));
        await Task.WhenAll(days.SelectMany(day => new[] { Task.Run(() => _store.RemoveListDayAsync("a", day)), Task.Run(() => _store.RemoveListDayAsync("a", day)) }));
        Assert.Empty(await _store.GetListDaysAsync("a"));
    }

    [Fact]
    public async Task An_empty_day_is_not_stored_and_removing_the_last_dish_takes_the_day_off()
    {
        Assert.False(await _store.AddListDayAsync("a", Day));
        Assert.Empty(await _store.GetListDaysAsync("a"));

        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 1);
        await _store.SetCalendarEntryAsync("a", Day, Meal.Dinner, "plov", 1);
        await _store.AddListDayAsync("a", Day);
        await _store.RemoveCalendarEntryAsync("a", Day, Meal.Lunch, "plov");
        Assert.Single(await _store.GetListDaysAsync("a"));
        await _store.RemoveCalendarEntryAsync("a", Day, Meal.Dinner, "plov");
        Assert.Empty(await _store.GetListDaysAsync("a"));
    }

    [Fact]
    public async Task A_day_added_while_its_last_dish_is_removed_does_not_stay_listed_empty()
    {
        var days = Enumerable.Range(0, 200).Select(i => Day.AddDays(i)).ToList();
        foreach (var day in days)
        {
            await _store.SetCalendarEntryAsync("a", day, Meal.Lunch, "plov", 1);
        }

        await Task.WhenAll(days.SelectMany(day => new[]
        {
            Task.Run(() => _store.AddListDayAsync("a", day)),
            Task.Run(() => _store.RemoveCalendarEntryAsync("a", day, Meal.Lunch, "plov"))
        }));

        Assert.Empty(await _store.GetListDaysAsync("a"));
    }

    [Fact]
    public async Task A_move_keeps_the_servings_and_leaves_other_accounts_alone()
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 6);
        await _store.SetCalendarEntryAsync("b", Day, Meal.Lunch, "plov", 1);

        Assert.Equal(CalendarMove.Moved, await _store.MoveCalendarEntryAsync("a", Day, Meal.Lunch, "plov", Day.AddDays(9), Meal.Breakfast));
        Assert.Equal(CalendarMove.Missing, await _store.MoveCalendarEntryAsync("a", Day, Meal.Lunch, "plov", Day, Meal.Dinner));
        Assert.Equal(CalendarMove.Moved, await _store.MoveCalendarEntryAsync("a", Day.AddDays(9), Meal.Breakfast, "plov", Day.AddDays(9), Meal.Breakfast));

        Assert.Equal(new[] { "01-09 Breakfast plov 6" }, await CalendarAsync("a", Day, Day.AddDays(9)));
        Assert.Equal(new[] { "12-31 Lunch plov 1" }, await CalendarAsync("b", Day, Day.AddDays(9)));
    }

    [Fact]
    public async Task A_move_onto_the_same_recipe_changes_nothing()
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 2);
        await _store.SetCalendarEntryAsync("a", Day.AddDays(1), Meal.Dinner, "plov", 5);
        await _store.AddListDayAsync("a", Day);

        Assert.Equal(CalendarMove.Occupied, await _store.MoveCalendarEntryAsync("a", Day, Meal.Lunch, "plov", Day.AddDays(1), Meal.Dinner));

        Assert.Equal(new[] { "12-31 Lunch plov 2", "01-01 Dinner plov 5" }, await CalendarAsync("a", Day, Day.AddDays(1)));
        Assert.Equal(new[] { Day }, await _store.GetListDaysAsync("a"));
    }

    [Fact]
    public async Task A_listed_day_leaves_the_list_with_its_last_dish_and_the_new_day_is_not_added()
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 1);
        await _store.SetCalendarEntryAsync("a", Day, Meal.Dinner, "borscht", 1);
        await _store.AddListDayAsync("a", Day);

        await _store.MoveCalendarEntryAsync("a", Day, Meal.Lunch, "plov", Day.AddDays(1), Meal.Lunch);
        Assert.Equal(new[] { Day }, await _store.GetListDaysAsync("a"));
        await _store.MoveCalendarEntryAsync("a", Day, Meal.Dinner, "borscht", Day.AddDays(1), Meal.Dinner);
        Assert.Empty(await _store.GetListDaysAsync("a"));
    }

    [Fact]
    public async Task A_move_whose_list_cleanup_fails_changes_nothing()
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 2);
        await _store.AddListDayAsync("a", Day);
        using (var db = _database.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER keep BEFORE DELETE ON \"ListDays\" BEGIN SELECT RAISE(ABORT, 'no'); END");
        }

        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => _store.MoveCalendarEntryAsync("a", Day, Meal.Lunch, "plov", Day.AddDays(1), Meal.Lunch));

        Assert.Equal(new[] { "12-31 Lunch plov 2" }, await CalendarAsync("a", Day, Day.AddDays(1)));
    }

    [Fact]
    public async Task A_removal_whose_list_cleanup_fails_changes_nothing()
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 2);
        await _store.AddListDayAsync("a", Day);
        using (var db = _database.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER keep BEFORE DELETE ON \"ListDays\" BEGIN SELECT RAISE(ABORT, 'no'); END");
        }

        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => _store.RemoveCalendarEntryAsync("a", Day, Meal.Lunch, "plov"));

        Assert.Equal(new[] { "12-31 Lunch plov 2" }, await CalendarAsync("a", Day, Day));
    }

    [Theory]
    [InlineData("remove")]
    [InlineData("move")]
    [InlineData("week")]
    public async Task A_day_left_with_unknown_recipes_only_leaves_the_list(string change)
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 2);
        await _store.SetCalendarEntryAsync("a", Day, Meal.Dinner, "gone", 1);
        await _store.SetCalendarEntryAsync("a", Day.AddDays(7), Meal.Dinner, "gone", 1); // the week move cannot take "gone"
        await _store.AddListDayAsync("a", Day);
        IReadOnlyCollection<string> catalogue = ["plov"];

        if (change == "remove")
        {
            await _store.RemoveCalendarEntryAsync("a", Day, Meal.Lunch, "plov", catalogue);
        }
        else if (change == "move")
        {
            await _store.MoveCalendarEntryAsync("a", Day, Meal.Lunch, "plov", Day.AddDays(1), Meal.Lunch, catalogue);
        }
        else
        {
            await _store.MoveCalendarWeekAsync("a", Day, Day.AddDays(7), catalogue);
        }

        Assert.Empty(await _store.GetListDaysAsync("a"));
        // The dish itself stays: the dataset may come back.
        Assert.Equal("gone", Assert.Single(await _store.GetCalendarAsync("a", Day, Day)).RecipeId);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task A_moved_hidden_dish_unlists_its_day_only_when_it_leaves_it(int days, bool listed)
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "gone", 1);
        await _store.AddListDayAsync("a", Day);

        Assert.Equal(CalendarMove.Moved,
            await _store.MoveCalendarEntryAsync("a", Day, Meal.Lunch, "gone", Day.AddDays(days), Meal.Dinner, ["plov"]));

        Assert.Equal(listed ? [Day] : [], await _store.GetListDaysAsync("a"));
    }

    public static TheoryData<string, string[]?, bool> Arrivals()
    {
        var data = new TheoryData<string, string[]?, bool>();
        foreach (var arrival in new[] { "add", "move", "week", "menu" })
        {
            data.Add(arrival, ["soup"], false); // "plov" left the catalogue: the row is stale
            data.Add(arrival, null, true); // the catalogue cannot be read: nothing is dropped
            data.Add(arrival, ["plov", "soup"], true); // still known: the day stays listed
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Arrivals))]
    public async Task A_dish_that_arrives_does_not_find_its_day_listed_by_a_stale_row(string arrival, string[]? catalogue, bool listed)
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 2);
        await _store.AddListDayAsync("a", Day);
        await _store.SetCalendarEntryAsync("a", Day.AddDays(arrival == "week" ? -7 : 1), Meal.Dinner, "soup", 1);

        if (arrival == "add")
        {
            await _store.SetCalendarEntryAsync("a", Day, Meal.Dinner, "soup", 1, catalogue);
        }
        else if (arrival == "move")
        {
            await _store.MoveCalendarEntryAsync("a", Day.AddDays(1), Meal.Dinner, "soup", Day, Meal.Dinner, catalogue);
        }
        else if (arrival == "week")
        {
            await _store.MoveCalendarWeekAsync("a", Day.AddDays(-7), Day, catalogue);
        }
        else
        {
            await _store.AddDishesAsync("a", [(Day, Meal.Dinner, "soup")], 1, listDays: false, catalogue);
        }

        Assert.Equal(listed ? [Day] : [], await _store.GetListDaysAsync("a"));
        Assert.Equal(2, (await _store.GetCalendarAsync("a", Day, Day)).Count);
    }

    [Fact]
    public async Task A_stale_row_stays_when_no_dish_arrives()
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "gone", 2);
        await _store.AddListDayAsync("a", Day);
        await _store.SetCalendarEntryAsync("a", Day.AddDays(-7), Meal.Lunch, "gone", 2);
        string[] catalogue = ["plov"];

        Assert.Equal(CalendarMove.Missing, await _store.MoveCalendarEntryAsync("a", Day.AddDays(1), Meal.Lunch, "plov", Day, Meal.Dinner, catalogue));
        Assert.Empty((await _store.MoveCalendarWeekAsync("a", Day.AddDays(-7), Day, catalogue)).Moved);
        await _store.AddDishesAsync("a", [(Day, Meal.Lunch, "gone")], 1, listDays: false, catalogue);

        Assert.Equal(new[] { Day }, await _store.GetListDaysAsync("a"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_gone_dish_that_moves_onto_a_stale_day_keeps_the_row(bool week)
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "gone", 2);
        await _store.AddListDayAsync("a", Day);
        await _store.SetCalendarEntryAsync("a", Day.AddDays(-7), Meal.Dinner, "gone", 1);

        if (week)
        {
            Assert.Single((await _store.MoveCalendarWeekAsync("a", Day.AddDays(-7), Day, ["plov"])).Moved);
        }
        else
        {
            Assert.Equal(CalendarMove.Moved, await _store.MoveCalendarEntryAsync("a", Day.AddDays(-7), Meal.Dinner, "gone", Day, Meal.Dinner, ["plov"]));
        }

        Assert.Equal(new[] { Day }, await _store.GetListDaysAsync("a"));
    }

    [Fact]
    public async Task A_week_move_drops_stale_rows_only_where_a_known_dish_arrives()
    {
        foreach (var day in new[] { Day, Day.AddDays(1) })
        {
            await _store.SetCalendarEntryAsync("a", day, Meal.Lunch, "gone", 2);
            await _store.AddListDayAsync("a", day);
        }

        await _store.SetCalendarEntryAsync("a", Day.AddDays(-7), Meal.Dinner, "gone", 1);
        await _store.SetCalendarEntryAsync("a", Day.AddDays(-6), Meal.Dinner, "plov", 1);

        Assert.Equal(2, (await _store.MoveCalendarWeekAsync("a", Day.AddDays(-7), Day, ["plov"])).Moved.Count);

        Assert.Equal(new[] { Day }, await _store.GetListDaysAsync("a"));
    }

    [Fact]
    public async Task A_day_without_a_known_dish_is_not_put_on_the_list()
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "gone", 1);

        Assert.False(await _store.AddListDayAsync("a", Day, ["plov"]));
        Assert.Empty(await _store.GetListDaysAsync("a"));

        await _store.SetCalendarEntryAsync("a", Day, Meal.Dinner, "plov", 1);
        Assert.True(await _store.AddListDayAsync("a", Day, ["plov"]));
        Assert.Equal(new[] { Day }, await _store.GetListDaysAsync("a"));
    }

    // SQLite takes one writer at a time, so the failure PostgreSQL gives to one of two writes at once is faked here.
    [Theory]
    [InlineData("remove")]
    [InlineData("move")]
    [InlineData("add")]
    public async Task A_write_that_lost_to_another_one_is_run_again(string change)
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 2);
        await _store.AddListDayAsync("a", Day);
        var conflict = new ConflictOnce("40001");
        _database.Interceptors = [conflict];

        if (change == "remove")
        {
            await _store.RemoveCalendarEntryAsync("a", Day, Meal.Lunch, "plov");
        }
        else if (change == "add")
        {
            // "plov" left the catalogue, so the row is stale.
            Assert.True(await _store.SetCalendarEntryAsync("a", Day, Meal.Dinner, "soup", 1, ["soup"]));
        }
        else
        {
            Assert.Equal(CalendarMove.Moved, await _store.MoveCalendarEntryAsync("a", Day, Meal.Lunch, "plov", Day.AddDays(1), Meal.Lunch));
        }

        Assert.Equal(new[] { System.Data.IsolationLevel.Serializable, System.Data.IsolationLevel.Serializable }, conflict.Levels);
        Assert.Empty(await _store.GetListDaysAsync("a"));
        string[] left = change switch
        {
            "remove" => [],
            "move" => ["01-01 Lunch plov 2"],
            _ => ["12-31 Lunch plov 2", "12-31 Dinner soup 1"]
        };
        Assert.Equal(left, await CalendarAsync("a", Day, Day.AddDays(1)));
    }

    // A lost connection counts as transient too, but the reply may be all that was lost: a second run would not find
    // the dish it has already moved.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_lost_connection_is_not_tried_again(bool removal)
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 2);
        var lost = new ConflictOnce(null);
        _database.Interceptors = [lost];

        await Assert.ThrowsAnyAsync<DbException>(() => removal
            ? _store.RemoveCalendarEntryAsync("a", Day, Meal.Lunch, "plov")
            : _store.MoveCalendarEntryAsync("a", Day, Meal.Lunch, "plov", Day.AddDays(1), Meal.Lunch));

        Assert.Single(lost.Levels);
    }

    private sealed class ConflictOnce(string? state) : DbTransactionInterceptor
    {
        public List<System.Data.IsolationLevel> Levels { get; } = [];

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            Levels.Add(transaction.IsolationLevel);
            return Levels.Count == 1 ? throw new Conflict(state) : ValueTask.FromResult(result);
        }
    }

    private sealed class Conflict(string? state) : DbException
    {
        public override bool IsTransient => true;
        public override string? SqlState => state;
    }

    [Fact]
    public async Task Two_moves_at_once_never_lose_or_double_a_dish()
    {
        var ids = Enumerable.Range(0, 50).Select(i => $"r{i}").ToList();
        foreach (var id in ids)
        {
            await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, id, 3);
        }

        // One dish to two places.
        foreach (var id in ids)
        {
            var results = await Task.WhenAll(
                Task.Run(() => _store.MoveCalendarEntryAsync("a", Day, Meal.Lunch, id, Day, Meal.Breakfast)),
                Task.Run(() => _store.MoveCalendarEntryAsync("a", Day, Meal.Lunch, id, Day, Meal.Dinner)));
            Assert.Equal(new[] { CalendarMove.Moved, CalendarMove.Missing }, results.Order());
        }

        var entries = await _store.GetCalendarAsync("a", Day, Day);
        Assert.Equal(ids.Order(), entries.Select(entry => entry.RecipeId).Order());

        // Two entries of one dish to one place.
        foreach (var entry in entries)
        {
            await _store.SetCalendarEntryAsync("a", Day.AddDays(1), entry.Meal, entry.RecipeId, 3);
            var results = await Task.WhenAll(
                Task.Run(() => _store.MoveCalendarEntryAsync("a", Day, entry.Meal, entry.RecipeId, Day.AddDays(2), Meal.Lunch)),
                Task.Run(() => _store.MoveCalendarEntryAsync("a", Day.AddDays(1), entry.Meal, entry.RecipeId, Day.AddDays(2), Meal.Lunch)));
            Assert.Equal(new[] { CalendarMove.Moved, CalendarMove.Occupied }, results.Order());
        }

        Assert.Equal(100, (await _store.GetCalendarAsync("a", Day, Day.AddDays(2))).Count);
    }

    [Fact]
    public async Task A_week_move_keeps_weekday_meal_and_servings_over_a_new_year()
    {
        // Day is Thursday 31 December 2026; the week starts on Monday 28 December.
        await _store.SetCalendarEntryAsync("a", Day.AddDays(-3), Meal.Breakfast, "eggs", 3);
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 6);
        await _store.SetCalendarEntryAsync("a", Day.AddDays(3), Meal.Dinner, "borscht", 4);
        await _store.SetCalendarEntryAsync("a", Day.AddDays(4), Meal.Dinner, "soup", 1); // the next week
        await _store.SetCalendarEntryAsync("b", Day, Meal.Lunch, "plov", 1);
        await _store.AddListDayAsync("b", Day);

        var result = await _store.MoveCalendarWeekAsync("a", Day, Day.AddDays(14));

        Assert.Equal(3, result.Moved.Count);
        Assert.Empty(result.Stayed);
        Assert.Equal(new[] { "01-04 Dinner soup 1", "01-11 Breakfast eggs 3", "01-14 Lunch plov 6", "01-17 Dinner borscht 4" },
            await CalendarAsync("a", Day.AddDays(-3), Day.AddDays(20)));
        Assert.Equal(new[] { "12-31 Lunch plov 1" }, await CalendarAsync("b", Day.AddDays(-3), Day.AddDays(20)));
        Assert.Equal(new[] { Day }, await _store.GetListDaysAsync("b"));
        Assert.Empty((await _store.MoveCalendarWeekAsync("a", Day, Day.AddDays(14))).Moved);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _store.MoveCalendarWeekAsync("a", Day, Day.AddDays(1)));
    }

    [Fact]
    public async Task A_week_move_leaves_taken_dishes_where_they_are_and_keeps_their_days_listed()
    {
        var next = Day.AddDays(7);
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 6);
        await _store.SetCalendarEntryAsync("a", Day, Meal.Dinner, "borscht", 1);
        await _store.SetCalendarEntryAsync("a", Day.AddDays(1), Meal.Dinner, "borscht", 1);
        await _store.SetCalendarEntryAsync("a", next, Meal.Lunch, "plov", 2);
        await _store.AddListDayAsync("a", Day);
        await _store.AddListDayAsync("a", Day.AddDays(1));

        var result = await _store.MoveCalendarWeekAsync("a", Day, next);

        Assert.Equal(new[] { (next, "borscht"), (next.AddDays(1), "borscht") }, result.Moved.Select(entry => (entry.Date, entry.RecipeId)));
        Assert.Equal(new[] { (Day, "plov") }, result.Stayed.Select(entry => (entry.Date, entry.RecipeId)));
        Assert.Equal(new[] { "12-31 Lunch plov 6", "01-07 Lunch plov 2", "01-07 Dinner borscht 1", "01-08 Dinner borscht 1" },
            await CalendarAsync("a", Day, next.AddDays(1)));
        // The day with a dish left stays listed, the emptied one leaves, the new days are not added.
        Assert.Equal(new[] { Day }, await _store.GetListDaysAsync("a"));
    }

    [Theory]
    [InlineData("CREATE TRIGGER keep BEFORE UPDATE ON \"CalendarEntries\" WHEN OLD.\"RecipeId\" = 'last' BEGIN SELECT RAISE(ABORT, 'no'); END")]
    [InlineData("CREATE TRIGGER keep BEFORE DELETE ON \"ListDays\" BEGIN SELECT RAISE(ABORT, 'no'); END")]
    public async Task A_week_move_that_fails_part_way_changes_nothing(string trigger)
    {
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "first", 2);
        await _store.SetCalendarEntryAsync("a", Day.AddDays(1), Meal.Lunch, "last", 2);
        await _store.AddListDayAsync("a", Day);
        using (var db = _database.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync(trigger);
        }

        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => _store.MoveCalendarWeekAsync("a", Day, Day.AddDays(7)));

        Assert.Equal(new[] { "12-31 Lunch first 2", "01-01 Lunch last 2" }, await CalendarAsync("a", Day, Day.AddDays(8)));
        Assert.Equal(new[] { Day }, await _store.GetListDaysAsync("a"));
    }

    [Fact]
    public async Task Two_week_moves_at_once_never_lose_or_double_a_dish()
    {
        var ids = Enumerable.Range(0, 30).Select(i => $"r{i}").ToList();
        foreach (var id in ids)
        {
            await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, id, 3);
        }

        // One week to two places: one of the two moves all of it.
        var results = await Task.WhenAll(
            Task.Run(() => _store.MoveCalendarWeekAsync("a", Day, Day.AddDays(7))),
            Task.Run(() => _store.MoveCalendarWeekAsync("a", Day, Day.AddDays(14))));

        Assert.Equal(new[] { 0, 30 }, results.Select(result => result.Moved.Count).Order());
        var entries = await _store.GetCalendarAsync("a", Day, Day.AddDays(14));
        Assert.Equal(ids.Order(), entries.Select(entry => entry.RecipeId).Order());

        // A dish moved on its own at the same time as its week.
        var from = entries[0].Date;
        var single = Task.Run(() => _store.MoveCalendarEntryAsync("a", from, Meal.Lunch, "r0", from, Meal.Dinner));
        var week = Task.Run(() => _store.MoveCalendarWeekAsync("a", from, from.AddDays(21)));
        await Task.WhenAll(single, week);

        Assert.Equal(ids.Order(), (await _store.GetCalendarAsync("a", Day, Day.AddDays(60))).Select(entry => entry.RecipeId).Order());
    }

    [Fact]
    public async Task Every_occurrence_of_a_dish_is_bought_and_named_once()
    {
        await _store.AddToPlanAsync("a", "plov");
        await _store.SetCalendarEntryAsync("a", Day, Meal.Lunch, "plov", 6);
        await _store.SetCalendarEntryAsync("a", Day, Meal.Dinner, "plov", 1);
        await _store.SetCalendarEntryAsync("a", Day.AddDays(1), Meal.Lunch, "plov", 1);
        await _store.SetCalendarEntryAsync("a", Day.AddDays(2), Meal.Lunch, "plov", 1); // not listed
        await _store.AddListDayAsync("a", Day);
        await _store.AddListDayAsync("a", Day.AddDays(1));
        var plov = new Recipe("Плов", new() { new("Рис", 500, "г") }) { Id = "plov" };

        var recipes = (await _store.GetToBuyAsync("a")).Of(new[] { plov });
        var line = Assert.Single(new ShoppingListGenerator().GenerateWithSources(recipes));

        Assert.Equal(("2 кг Рис", 4), (line.Item.ToString(), recipes.Count));
        Assert.Same(plov, Assert.Single(line.Recipes));
    }

    [Fact]
    public async Task A_save_for_a_missing_account_still_fails() =>
        await Assert.ThrowsAsync<DbUpdateException>(() => _store.SaveRecipeAsync("nobody", "plov"));

    [Fact]
    public async Task An_older_sqlite_file_keeps_its_data_and_gets_the_new_tables()
    {
        using (var db = _database.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("DROP TABLE \"SavedRecipes\"; DROP TABLE \"CalendarEntries\"; DROP TABLE \"ListDays\"");
        }

        await _store.AddToPlanAsync("a", "plov");
        using var services = new ServiceCollection()
            .AddSingleton<IDbContextFactory<AppDbContext>>(_database).BuildServiceProvider();

        services.InitializeDatabase();
        await _store.SaveRecipeAsync("a", "borscht");
        await _store.SetCalendarEntryAsync("a", Day, Meal.Dinner, "plov", 4);
        Assert.True(await _store.AddListDayAsync("a", Day));
        services.InitializeDatabase();

        Assert.Equal(new[] { Day }, await _store.GetListDaysAsync("a"));
        Assert.Equal(new[] { "plov" }, await _store.GetPlanAsync("a"));
        Assert.Equal(new[] { "borscht" }, await _store.GetSavedAsync("a"));
        Assert.Equal(new[] { "12-31 Dinner plov 4" }, await CalendarAsync("a", Day, Day));
    }

    [Fact]
    public async Task Each_user_has_their_own_search_words()
    {
        await _store.SaveSearchWordAsync("a", "silpo", "Рис", "рис довгий");
        await _store.SaveSearchWordAsync("a", "silpo", "Рис", "рис басматі");
        await _store.SaveSearchWordAsync("b", "silpo", "Рис", "рис круглий");

        Assert.Equal("рис басматі", (await _store.GetSearchWordsAsync("a", "silpo"))["Рис"]);
        Assert.Equal("рис круглий", (await _store.GetSearchWordsAsync("b", "silpo"))["Рис"]);
    }

    [Fact]
    public void Each_user_has_their_own_silpo_connection()
    {
        var tokens = new SilpoTokenStore(_database, new EphemeralDataProtectionProvider());
        tokens.SaveTokens("a", new SilpoTokens("client", "access", null, DateTimeOffset.UtcNow));

        Assert.NotNull(tokens.GetTokens("a"));
        Assert.Null(tokens.GetTokens("b"));
    }

    [Fact]
    public void An_unknown_amount_is_merged_into_a_known_one()
    {
        var list = new ShoppingListGenerator().GenerateShoppingList(new[]
        {
            new Recipe("a", new() { new("Сіль", 1, "ч. л."), new("Перець", 0, "за смаком") }),
            new Recipe("b", new() { new("сіль", 0, "за смаком"), new("Сіль морська", 0, "щіпка") })
        });

        Assert.Equal(new[] { "1 ч. л. Сіль", "за смаком Перець", "щіпка Сіль морська" }, list.Select(item => item.ToString()));
        // "Сіль морська" shares the store rule with "Сіль": still one product line.
        var salt = Assert.Single(IngredientNeeds.Build(list), need => need.Name == "Сіль");
        Assert.Equal("1 ч. л.", salt.AmountText);
    }

    [Fact]
    public void A_provider_uri_becomes_a_connection_string()
    {
        var parsed = new NpgsqlConnectionStringBuilder(DatabaseSetup.FromUri(
            "postgresql://owner:p%40ss@host.example/buyandcook?sslmode=require&channel_binding=require"));

        Assert.Equal(("host.example", 5432, "buyandcook"), (parsed.Host, parsed.Port, parsed.Database));
        Assert.Equal(("owner", "p@ss"), (parsed.Username, parsed.Password));
        Assert.Equal((SslMode.Require, ChannelBinding.Require), (parsed.SslMode, parsed.ChannelBinding));
        Assert.Equal("Host=db", DatabaseSetup.FromUri("Host=db"));
    }
}
