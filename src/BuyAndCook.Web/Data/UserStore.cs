using Microsoft.EntityFrameworkCore;

namespace BuyAndCook.Web.Data;

/// <summary>What each account keeps: the recipe plan, saved recipes, the calendar and its own product search words.</summary>
public sealed class UserStore(IDbContextFactory<AppDbContext> contexts)
{
    public async Task<IReadOnlyList<string>> GetPlanAsync(string userId)
    {
        await using var db = await contexts.CreateDbContextAsync();
        return await db.PlanItems.Where(item => item.UserId == userId).Select(item => item.RecipeId).ToListAsync();
    }

    public async Task AddToPlanAsync(string userId, string recipeId)
    {
        await using var db = await contexts.CreateDbContextAsync();
        if (await db.PlanItems.FindAsync(userId, recipeId) == null)
        {
            db.PlanItems.Add(new PlanItem { UserId = userId, RecipeId = recipeId });
            await db.SaveChangesAsync();
        }
    }

    public async Task RemoveFromPlanAsync(string userId, string recipeId)
    {
        await using var db = await contexts.CreateDbContextAsync();
        await db.PlanItems.Where(item => item.UserId == userId && item.RecipeId == recipeId).ExecuteDeleteAsync();
    }

    public async Task<IReadOnlyList<string>> GetSavedAsync(string userId)
    {
        await using var db = await contexts.CreateDbContextAsync();
        return await db.SavedRecipes.Where(item => item.UserId == userId).Select(item => item.RecipeId).ToListAsync();
    }

    public async Task SaveRecipeAsync(string userId, string recipeId)
    {
        await using var db = await contexts.CreateDbContextAsync();
        if (await db.SavedRecipes.FindAsync(userId, recipeId) != null)
        {
            return;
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
    }

    public async Task RemoveSavedAsync(string userId, string recipeId)
    {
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
        return entries.OrderBy(entry => entry.Date).ThenBy(entry => entry.Meal)
            .ThenBy(entry => entry.RecipeId, StringComparer.Ordinal).ToList();
    }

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

    public async Task SetCalendarEntryAsync(string userId, DateOnly date, Meal meal, string recipeId, int servings)
    {
        if (await UpdateCalendarServingsAsync(userId, date, meal, recipeId, servings))
        {
            return;
        }

        await using var db = await contexts.CreateDbContextAsync();
        db.CalendarEntries.Add(new CalendarEntry { UserId = userId, Date = date, Meal = meal, RecipeId = recipeId, Servings = servings });
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Another write added the row first: this one still sets the servings.
            if (!await UpdateCalendarServingsAsync(userId, date, meal, recipeId, servings))
            {
                throw;
            }
        }
    }

    public async Task RemoveCalendarEntryAsync(string userId, DateOnly date, Meal meal, string recipeId)
    {
        await using var db = await contexts.CreateDbContextAsync();
        await db.CalendarEntries
            .Where(entry => entry.UserId == userId && entry.Date == date && entry.Meal == meal && entry.RecipeId == recipeId)
            .ExecuteDeleteAsync();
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
}
