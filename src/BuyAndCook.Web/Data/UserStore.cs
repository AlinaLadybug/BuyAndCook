using System.Data;
using System.Data.Common;
using System.Diagnostics;
using BuyAndCook.Application.Services;
using BuyAndCook.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace BuyAndCook.Web.Data;

/// <summary>What the shopping list is made of: the planned recipes and the calendar entries of the listed days.</summary>
public sealed record ToBuy(IReadOnlyCollection<string> Plan, IReadOnlyList<CalendarEntry> Days)
{
    public IEnumerable<string> RecipeIds => Plan.Concat(Days.Select(entry => entry.RecipeId));

    /// <summary>Each recipe as often as it is bought, in the given order. One that left the dataset is skipped.</summary>
    public List<Recipe> Of(IEnumerable<Recipe> recipes) => Dishes(recipes).Select(dish => dish.Recipe).ToList();

    /// <summary>The same, each with the servings of its calendar day; none for a planned one. What the shopping list counts.</summary>
    public List<(Recipe Recipe, int? Servings)> Dishes(IEnumerable<Recipe> recipes)
    {
        var chosen = Plan.Select(id => (Id: id, Servings: (int?)null))
            .Concat(Days.Select(entry => (Id: entry.RecipeId, Servings: (int?)entry.Servings)))
            .ToLookup(dish => dish.Id, dish => dish.Servings);
        return recipes.SelectMany(recipe => chosen[recipe.Id], (recipe, servings) => (recipe, servings)).ToList();
    }

    /// <summary>What the list says when it counts a dish of a day whole, for want of the servings of its recipe; else empty.</summary>
    public string WholeRecipesNote(IEnumerable<Recipe> recipes)
    {
        var names = Dishes(recipes).Where(dish => dish.Servings != null && dish.Recipe.Servings is not > 0)
            .Select(dish => dish.Recipe.Name).Distinct().ToList();
        return names.Count == 0 ? "" : $"Порції в рецепті не вказані, тому пораховано весь рецепт: {string.Join(", ", names)}.";
    }
}

public enum CalendarMove
{
    Moved,
    Missing,
    Occupied
}

/// <summary>What a week move did: the dishes it moved, on their new days, and those still in the week they were in.</summary>
public sealed record WeekMove(IReadOnlyList<CalendarEntry> Moved, IReadOnlyList<CalendarEntry> Stayed);

/// <summary>What adding a menu did: the dishes it added and those that were in their meal already.</summary>
public sealed record MenuAdd(IReadOnlyList<CalendarEntry> Added, IReadOnlyList<CalendarEntry> AlreadyThere);

/// <summary>What each account keeps: the recipe plan, saved recipes, the calendar, the days and ticks of the shopping list and its own product search words.</summary>
public sealed partial class UserStore(IDbContextFactory<AppDbContext> contexts)
{
    public async Task<IReadOnlyList<string>> GetPlanAsync(string userId)
    {
        await using var db = await contexts.CreateDbContextAsync();
        return await db.PlanItems.Where(item => item.UserId == userId).Select(item => item.RecipeId).ToListAsync();
    }

    /// <summary>False, and nothing stored, for an own recipe the person no longer has. The same for saving and the calendar.</summary>
    public async Task<bool> AddToPlanAsync(string userId, string recipeId)
    {
        if (OwnRecipe.IsOwnId(recipeId))
        {
            return await WriteOwnAsync(userId, recipeId, db => PutInPlanAsync(db, userId, recipeId));
        }

        await using var db = await contexts.CreateDbContextAsync();
        await PutInPlanAsync(db, userId, recipeId);
        await db.SaveChangesAsync();
        return true;
    }

    private static async Task PutInPlanAsync(AppDbContext db, string userId, string recipeId)
    {
        if (await db.PlanItems.FindAsync(userId, recipeId) == null)
        {
            db.PlanItems.Add(new PlanItem { UserId = userId, RecipeId = recipeId });
        }
    }

    // It may have been deleted in another tab. One transaction, as the delete is, so that the delete cannot slip
    // between the check and the write.
    private Task<bool> WriteOwnAsync(string userId, string recipeId, Func<AppDbContext, Task> write) => SerializableAsync(async db =>
    {
        if (!await db.OwnRecipes.AnyAsync(own => own.UserId == userId && own.Id == recipeId))
        {
            return false;
        }

        await write(db);
        await db.SaveChangesAsync();
        return true;
    }, retryTaken: true);

    public async Task RemoveFromPlanAsync(string userId, string recipeId)
    {
        await using var db = await contexts.CreateDbContextAsync();
        await db.PlanItems.Where(item => item.UserId == userId && item.RecipeId == recipeId).ExecuteDeleteAsync();
    }

    // The saved-recipe writes still running, per user: a page opened right after a press must not read past them.
    // In memory is enough, as the site runs as one process.
    private readonly Dictionary<string, HashSet<SavedWrite>> _savedWrites = [];

    internal TimeSpan SavedWriteWait { get; init; } = TimeSpan.FromSeconds(5);

    internal int UsersWithSavedWrites
    {
        get { lock (_savedWrites) { return _savedWrites.Count; } }
    }

    // Done when disposed, whether the write succeeded or not: a failed one never fails a read.
    private sealed class SavedWrite : TaskCompletionSource, IDisposable
    {
        private readonly UserStore _store;
        private readonly string _userId;

        public SavedWrite(UserStore store, string userId) : base(TaskCreationOptions.RunContinuationsAsynchronously)
        {
            (_store, _userId) = (store, userId);
            lock (store._savedWrites)
            {
                if (!store._savedWrites.TryGetValue(userId, out var writes))
                {
                    store._savedWrites[userId] = writes = [];
                }

                writes.Add(this);
            }
        }

        public void Dispose()
        {
            lock (_store._savedWrites)
            {
                var writes = _store._savedWrites[_userId];
                writes.Remove(this);
                if (writes.Count == 0)
                {
                    _store._savedWrites.Remove(_userId);
                }
            }

            SetResult();
        }
    }

    public async Task<IReadOnlyList<string>> GetSavedAsync(string userId)
    {
        Task[] running;
        lock (_savedWrites)
        {
            running = _savedWrites.TryGetValue(userId, out var writes) ? [.. writes.Select(write => write.Task)] : [];
        }

        // A write that hangs does not hold the page: after the limit it reads what is there.
        await Task.WhenAll(running).WaitAsync(SavedWriteWait).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        await using var db = await contexts.CreateDbContextAsync();
        return await db.SavedRecipes.Where(item => item.UserId == userId).Select(item => item.RecipeId).ToListAsync();
    }

    public async Task<bool> SaveRecipeAsync(string userId, string recipeId)
    {
        using var write = new SavedWrite(this, userId); // first, before any await
        if (OwnRecipe.IsOwnId(recipeId))
        {
            return await WriteOwnAsync(userId, recipeId, async own =>
            {
                if (await own.SavedRecipes.FindAsync(userId, recipeId) == null)
                {
                    own.SavedRecipes.Add(new SavedRecipe { UserId = userId, RecipeId = recipeId });
                }
            });
        }

        await using var db = await contexts.CreateDbContextAsync();
        if (await db.SavedRecipes.FindAsync(userId, recipeId) != null)
        {
            return true;
        }

        db.SavedRecipes.Add(new SavedRecipe { UserId = userId, RecipeId = recipeId });
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // The same save ran twice at once and the other one wrote the row first.
            if (!await db.SavedRecipes.AnyAsync(item => item.UserId == userId && item.RecipeId == recipeId))
            {
                throw;
            }
        }

        return true;
    }

    public async Task RemoveSavedAsync(string userId, string recipeId)
    {
        using var write = new SavedWrite(this, userId); // first, before any await
        await using var db = await contexts.CreateDbContextAsync();
        await db.SavedRecipes.Where(item => item.UserId == userId && item.RecipeId == recipeId).ExecuteDeleteAsync();
    }

    public async Task<IReadOnlyList<CalendarEntry>> GetCalendarAsync(string userId, DateOnly from, DateOnly to)
    {
        await using var db = await contexts.CreateDbContextAsync();
        var entries = await db.CalendarEntries
            .Where(entry => entry.UserId == userId && entry.Date >= from && entry.Date <= to)
            .ToListAsync();
        // Sorted here: the database would order the meals by name.
        return Ordered(entries);
    }

    private static List<CalendarEntry> Ordered(IEnumerable<CalendarEntry> entries) => entries
        .OrderBy(entry => entry.Date).ThenBy(entry => entry.Meal)
        .ThenBy(entry => entry.RecipeId, StringComparer.Ordinal).ToList();

    /// <summary>Changes the servings of a dish that is still in the calendar; false when it is not.</summary>
    public async Task<bool> UpdateCalendarServingsAsync(string userId, DateOnly date, Meal meal, string recipeId, int servings)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(servings, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(servings, 20);
        await using var db = await contexts.CreateDbContextAsync();
        return await db.CalendarEntries
            .Where(entry => entry.UserId == userId && entry.Date == date && entry.Meal == meal && entry.RecipeId == recipeId)
            .ExecuteUpdateAsync(set => set.SetProperty(entry => entry.Servings, servings)) > 0;
    }

    /// <summary>Adds the dish, or sets the servings of one that is there. The day is not put on the shopping list.</summary>
    public Task<bool> SetCalendarEntryAsync(string userId, DateOnly date, Meal meal, string recipeId, int servings,
        IReadOnlyCollection<string>? catalogueIds = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(servings, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(servings, 20);
        return SerializableAsync(async db =>
        {
            if (OwnRecipe.IsOwnId(recipeId) && !await db.OwnRecipes.AnyAsync(own => own.UserId == userId && own.Id == recipeId))
            {
                return false;
            }

            await DropStaleListDayAsync(db, userId, date, catalogueIds);
            if (await db.CalendarEntries.FindAsync(userId, date, meal, recipeId) is { } entry)
            {
                entry.Servings = servings;
            }
            else
            {
                db.CalendarEntries.Add(new CalendarEntry { UserId = userId, Date = date, Meal = meal, RecipeId = recipeId, Servings = servings });
            }

            await db.SaveChangesAsync();
            return true;
        }, retryTaken: true);
    }

    public Task RemoveCalendarEntryAsync(string userId, DateOnly date, Meal meal, string recipeId,
        IReadOnlyCollection<string>? catalogueIds = null) => SerializableAsync(async db =>
    {
        await db.CalendarEntries
            .Where(entry => entry.UserId == userId && entry.Date == date && entry.Meal == meal && entry.RecipeId == recipeId)
            .ExecuteDeleteAsync();
        return await DropEmptyListDayAsync(db, userId, date, catalogueIds);
    });

    /// <summary>Moves a dish with its servings. The new day is not put on the shopping list.</summary>
    public async Task<CalendarMove> MoveCalendarEntryAsync(string userId, DateOnly date, Meal meal, string recipeId, DateOnly toDate, Meal toMeal,
        IReadOnlyCollection<string>? catalogueIds = null)
    {
        try
        {
            // The cleanup belongs to the move: a dish is never moved by a call that reports a failure.
            return await SerializableAsync(async db =>
            {
                var dish = db.CalendarEntries
                    .Where(entry => entry.UserId == userId && entry.Date == date && entry.Meal == meal && entry.RecipeId == recipeId);
                // Before the dish arrives, and only if a known one does: a "gone" dish leaves the row as it is.
                if (catalogueIds != null && await KnownDishes(db, userId, date, catalogueIds)
                    .AnyAsync(entry => entry.Meal == meal && entry.RecipeId == recipeId))
                {
                    await DropStaleListDayAsync(db, userId, toDate, catalogueIds);
                }

                // One statement: the entry is never lost or doubled, and of two moves at once only one finds it.
                var moved = await dish
                    .ExecuteUpdateAsync(set => set.SetProperty(entry => entry.Date, toDate).SetProperty(entry => entry.Meal, toMeal));
                if (moved == 0)
                {
                    return CalendarMove.Missing;
                }

                // Within a day nothing leaves it, even when the dish is a hidden one.
                if (toDate != date)
                {
                    await DropEmptyListDayAsync(db, userId, date, catalogueIds);
                }

                return CalendarMove.Moved;
            });
        }
        catch (Exception ex) when (DatabaseError(ex) != null)
        {
            // The transaction is rolled back by now: PostgreSQL takes no query in a failed one.
            await using var db = await contexts.CreateDbContextAsync();
            if (!await db.CalendarEntries.AnyAsync(entry => entry.UserId == userId && entry.Date == toDate && entry.Meal == toMeal && entry.RecipeId == recipeId))
            {
                throw;
            }

            return CalendarMove.Occupied;
        }
    }

    /// <summary>
    /// Puts the dishes into the calendar and, when asked, their days on the shopping list. Nothing is replaced: a dish
    /// that is in its meal already keeps its servings. All or nothing.
    /// </summary>
    public Task<MenuAdd> AddDishesAsync(string userId, IReadOnlyCollection<(DateOnly Date, Meal Meal, string RecipeId)> dishes,
        int servings, bool listDays, IReadOnlyCollection<string>? catalogueIds = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(servings, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(servings, 20);
        return SerializableAsync(async db =>
        {
            var dates = dishes.Select(dish => dish.Date).Distinct().ToList();
            var stored = await db.CalendarEntries.AsNoTracking()
                .Where(entry => entry.UserId == userId && dates.Contains(entry.Date)).ToListAsync();
            var added = new List<CalendarEntry>();
            var there = new List<CalendarEntry>();
            // The same order in every call, so that two of them wait for each other instead of deadlocking.
            foreach (var (date, meal, recipeId) in dishes.Distinct().OrderBy(dish => dish.Date).ThenBy(dish => dish.Meal)
                .ThenBy(dish => dish.RecipeId, StringComparer.Ordinal))
            {
                if (stored.Find(entry => entry.Date == date && entry.Meal == meal && entry.RecipeId == recipeId) is { } found)
                {
                    there.Add(found);
                    continue;
                }

                var entry = new CalendarEntry { UserId = userId, Date = date, Meal = meal, RecipeId = recipeId, Servings = servings };
                db.CalendarEntries.Add(entry);
                added.Add(entry);
            }

            if (listDays)
            {
                var listed = await db.ListDays.Where(day => day.UserId == userId && dates.Contains(day.Date))
                    .Select(day => day.Date).ToListAsync();
                db.ListDays.AddRange(dates.Except(listed).Order().Select(date => new ListDay { UserId = userId, Date = date }));
            }
            else
            {
                // Not saved yet, so the new dishes do not count here.
                foreach (var date in added.Select(entry => entry.Date).Distinct())
                {
                    await DropStaleListDayAsync(db, userId, date, catalogueIds);
                }
            }

            await db.SaveChangesAsync();
            return new MenuAdd(added, there);
        }, retryTaken: true);
    }

    // The days a dish or a week can be put on. A year typed with two digits reads as year 27: nothing goes that far
    // back. The last one leaves room for the whole week and its neighbours.
    public static readonly DateOnly FirstTargetDate = new(2000, 1, 1);
    public static readonly DateOnly LastDate = new(9999, 12, 19);

    public static DateOnly Monday(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    /// <summary>
    /// Moves every dish of the week of <paramref name="from"/> to the same weekday and meal of the week of <paramref name="to"/>.
    /// A dish that is already there stays. All or nothing; the new days are not put on the shopping list.
    /// </summary>
    public async Task<WeekMove> MoveCalendarWeekAsync(string userId, DateOnly from, DateOnly to,
        IReadOnlyCollection<string>? catalogueIds = null)
    {
        var monday = Monday(from);
        var shift = Monday(to).DayNumber - monday.DayNumber;
        ArgumentOutOfRangeException.ThrowIfZero(shift, nameof(to));
        return await SerializableAsync(db => MoveWeekAsync(db, userId, monday, shift, catalogueIds), retryTaken: true);
    }

    /// <summary>
    /// Runs a write in a serializable transaction and runs it again when it lost to another one: two writes at once
    /// must not both leave the day they emptied on the shopping list, or both take the last place.
    /// </summary>
    internal async Task<T> SerializableAsync<T>(Func<AppDbContext, Task<T>> write, bool retryTaken = false)
    {
        var spent = Stopwatch.StartNew();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var db = await contexts.CreateDbContextAsync();
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
                var result = await write(db);
                await transaction.CommitAsync();
                return result;
            }
            // Another write got in the way: PostgreSQL could not serialize the two, or a place was taken meanwhile.
            // The next try sees what the other one did. The random pause keeps the two from meeting again.
            // Only these: a lost connection is not retried, its reply may be all that was lost.
            catch (Exception ex) when (attempt < 8 && spent.Elapsed < TimeSpan.FromSeconds(2) && DatabaseError(ex)?.SqlState is { } state
                && (state is "40001" or "40P01" || retryTaken && state is "23505"))
            {
                await Task.Delay(Random.Shared.Next(20 * attempt));
            }
        }
    }

    // EF wraps some of them, a serialization failure among these, so the cause is looked at too.
    private static DbException? DatabaseError(Exception ex) =>
        ex as DbException ?? ex.InnerException as DbException ?? ex.InnerException?.InnerException as DbException;

    private static async Task<WeekMove> MoveWeekAsync(AppDbContext db, string userId, DateOnly monday, int shift,
        IReadOnlyCollection<string>? catalogueIds)
    {
        var sunday = monday.AddDays(6);
        var week = db.CalendarEntries.AsNoTracking()
            .Where(entry => entry.UserId == userId && entry.Date >= monday && entry.Date <= sunday);
        var moved = new List<CalendarEntry>();
        var left = new HashSet<DateOnly>();
        // The same order in every call, so that two of them wait for each other instead of deadlocking.
        var dishes = Ordered(await week.ToListAsync());
        if (catalogueIds != null)
        {
            var (newMonday, newSunday) = (monday.AddDays(shift), sunday.AddDays(shift));
            var taken = (await db.CalendarEntries.AsNoTracking()
                    .Where(entry => entry.UserId == userId && entry.Date >= newMonday && entry.Date <= newSunday).ToListAsync())
                .Select(entry => (entry.Date, entry.Meal, entry.RecipeId)).ToHashSet();
            // The days a known dish is about to arrive on, before it does.
            foreach (var date in dishes.Select(dish => dish.Date).Distinct())
            {
                var known = await KnownDishes(db, userId, date, catalogueIds).AsNoTracking().ToListAsync();
                var newDate = date.AddDays(shift);
                if (known.Any(dish => !taken.Contains((newDate, dish.Meal, dish.RecipeId))))
                {
                    await DropStaleListDayAsync(db, userId, newDate, catalogueIds);
                }
            }
        }

        foreach (var dish in dishes)
        {
            var (date, meal, recipeId, newDate) = (dish.Date, dish.Meal, dish.RecipeId, dish.Date.AddDays(shift));
            // One statement per dish: it is never lost or doubled, and one moved meanwhile is not found.
            if (await db.CalendarEntries
                .Where(entry => entry.UserId == userId && entry.Date == date && entry.Meal == meal && entry.RecipeId == recipeId
                    && !db.CalendarEntries.Any(other => other.UserId == userId && other.Date == newDate && other.Meal == meal && other.RecipeId == recipeId))
                .ExecuteUpdateAsync(set => set.SetProperty(entry => entry.Date, newDate)) > 0)
            {
                dish.Date = newDate;
                moved.Add(dish);
                left.Add(date);
            }
        }

        foreach (var day in left)
        {
            await DropEmptyListDayAsync(db, userId, day, catalogueIds);
        }

        return new WeekMove(moved, Ordered(await week.ToListAsync()));
    }

    // A day without dishes leaves the shopping list. With the catalogue ids, a dish of a recipe that is neither there
    // nor among the own ones does not count: it stays stored, as the dataset may come back.
    private static Task<int> DropEmptyListDayAsync(AppDbContext db, string userId, DateOnly date, IReadOnlyCollection<string>? catalogueIds)
    {
        var dishes = KnownDishes(db, userId, date, catalogueIds);
        return db.ListDays.Where(day => day.UserId == userId && day.Date == date && !dishes.Any()).ExecuteDeleteAsync();
    }

    // For a day a dish is about to arrive on: a row left without known dishes must not list the new one unasked.
    // Nothing is dropped when the catalogue cannot be read.
    private static Task DropStaleListDayAsync(AppDbContext db, string userId, DateOnly date, IReadOnlyCollection<string>? catalogueIds) =>
        catalogueIds == null ? Task.CompletedTask : DropEmptyListDayAsync(db, userId, date, catalogueIds);

    private static IQueryable<CalendarEntry> KnownDishes(AppDbContext db, string userId, DateOnly date, IReadOnlyCollection<string>? catalogueIds)
    {
        var dishes = db.CalendarEntries.Where(entry => entry.UserId == userId && entry.Date == date);
        if (catalogueIds != null)
        {
            var known = catalogueIds.ToList();
            dishes = dishes.Where(entry => known.Contains(entry.RecipeId)
                || db.OwnRecipes.Any(own => own.UserId == userId && own.Id == entry.RecipeId));
        }

        return dishes;
    }

    public async Task<IReadOnlyList<DateOnly>> GetListDaysAsync(string userId)
    {
        await using var db = await contexts.CreateDbContextAsync();
        return await db.ListDays.Where(day => day.UserId == userId).Select(day => day.Date).OrderBy(date => date).ToListAsync();
    }

    /// <summary>False, and nothing stored, when the day has no dishes; with the catalogue ids, no known ones.</summary>
    // One transaction, so that the last dish cannot leave between the check and the insert.
    public Task<bool> AddListDayAsync(string userId, DateOnly date, IReadOnlyCollection<string>? catalogueIds = null) => SerializableAsync(async db =>
    {
        if (!await KnownDishes(db, userId, date, catalogueIds).AnyAsync())
        {
            return false;
        }

        if (await db.ListDays.FindAsync(userId, date) == null)
        {
            db.ListDays.Add(new ListDay { UserId = userId, Date = date });
            await db.SaveChangesAsync();
        }

        return true;
    }, retryTaken: true);

    public async Task RemoveListDayAsync(string userId, DateOnly date)
    {
        await using var db = await contexts.CreateDbContextAsync();
        await db.ListDays.Where(day => day.UserId == userId && day.Date == date).ExecuteDeleteAsync();
    }

    public async Task<ToBuy> GetToBuyAsync(string userId)
    {
        var plan = await GetPlanAsync(userId);
        await using var db = await contexts.CreateDbContextAsync();
        var entries = await db.CalendarEntries
            .Where(entry => entry.UserId == userId && db.ListDays.Any(day => day.UserId == userId && day.Date == entry.Date))
            .ToListAsync();
        return new ToBuy(plan, Ordered(entries));
    }

    public async Task<IReadOnlyDictionary<string, string>> GetSearchWordsAsync(string userId, string providerId)
    {
        await using var db = await contexts.CreateDbContextAsync();
        return await db.SearchWords
            .Where(word => word.UserId == userId && word.ProviderId == providerId)
            .ToDictionaryAsync(word => word.Ingredient, word => word.Query);
    }

    public async Task SaveSearchWordAsync(string userId, string providerId, string ingredient, string query)
    {
        await using var db = await contexts.CreateDbContextAsync();
        if (await db.SearchWords.FindAsync(userId, providerId, ingredient) is { } word)
        {
            word.Query = query;
        }
        else
        {
            db.SearchWords.Add(new SearchWord { UserId = userId, ProviderId = providerId, Ingredient = ingredient, Query = query });
        }

        await db.SaveChangesAsync();
    }

    /// <summary>The ticked lines by <c>ShoppingListGenerator.KeyOf</c>, each with the amount it had when ticked.</summary>
    public async Task<IReadOnlyDictionary<(string Product, string Unit), double>> GetTicksAsync(string userId)
    {
        await using var db = await contexts.CreateDbContextAsync();
        return await db.ListTicks.Where(tick => tick.UserId == userId)
            .ToDictionaryAsync(tick => (tick.Product, tick.Unit), tick => tick.Quantity);
    }

    /// <summary>A line stays ticked until more of it is needed than when it was ticked.</summary>
    public static bool IsTicked(IReadOnlyDictionary<(string Product, string Unit), double> ticks, Ingredient line) =>
        ticks.TryGetValue(ShoppingListGenerator.KeyOf(line), out var ticked)
        && ShoppingListGenerator.BaseQuantityOf(line) <= ticked;

    public async Task SetTickAsync(string userId, Ingredient line)
    {
        var (product, unit) = ShoppingListGenerator.KeyOf(line);
        var quantity = ShoppingListGenerator.BaseQuantityOf(line);
        await using var db = await contexts.CreateDbContextAsync();
        var stored = db.ListTicks.Where(tick => tick.UserId == userId && tick.Product == product && tick.Unit == unit);
        // Never lowered: a tab that still shows a smaller amount must not undo a later tick.
        Task<int> RaiseAsync() => stored.ExecuteUpdateAsync(set => set.SetProperty(tick => tick.Quantity,
            tick => tick.Quantity > quantity ? tick.Quantity : quantity));
        if (await RaiseAsync() > 0)
        {
            return;
        }

        db.ListTicks.Add(new ListTick { UserId = userId, Product = product, Unit = unit, Quantity = quantity });
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Another write added the row first: this one still counts.
            if (await RaiseAsync() == 0)
            {
                throw;
            }
        }
    }

    public async Task RemoveTickAsync(string userId, (string Product, string Unit) key)
    {
        var (product, unit) = key;
        await using var db = await contexts.CreateDbContextAsync();
        await db.ListTicks.Where(tick => tick.UserId == userId && tick.Product == product && tick.Unit == unit)
            .ExecuteDeleteAsync();
    }

    /// <summary>Forgets the ticks of lines that left the list. <paramref name="present"/> holds the key of every line on it.</summary>
    public async Task RemoveStaleTicksAsync(string userId, IEnumerable<(string Product, string Unit)> present)
    {
        var keep = present.ToHashSet();
        foreach (var key in (await GetTicksAsync(userId)).Keys.Where(key => !keep.Contains(key)))
        {
            await RemoveTickAsync(userId, key);
        }
    }

    /// <summary>
    /// For after a removal, or a read of the list: forgets the ticks of lines that what is stored no longer has.
    /// A failure is only logged: the removal or the read it follows has succeeded.
    /// </summary>
    public async Task ForgetStaleTicksAsync(string userId, RecipeLibrary library, ILogger logger, ToBuy? stored = null)
    {
        try
        {
            stored ??= await GetToBuyAsync(userId);
            // Loaded here: with the catalogue alone, the ticks of own ingredients would be deleted.
            // Own recipes are read only when what is bought names one.
            var recipes = await library.GetAsync(stored.RecipeIds.Any(OwnRecipe.IsOwnId) ? userId : null);
            var lines = new ShoppingListGenerator().GenerateShoppingList(stored.Dishes(recipes));
            await RemoveStaleTicksAsync(userId, lines.Select(ShoppingListGenerator.KeyOf));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Stale list ticks removal failed");
        }
    }
}
