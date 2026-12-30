using Microsoft.EntityFrameworkCore;

namespace BuyAndCook.Web.Data;

/// <summary>What each account keeps: the recipe plan, saved recipes and its own product search words.</summary>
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
