using BuyAndCook.Application.Abstractions;
using BuyAndCook.Domain.Models;

namespace BuyAndCook.Web.Data;

/// <summary>
/// The recipes one person can use: the shared catalogue and their own. The catalogue is cached for the whole
/// process, so own recipes are never put into it.
/// </summary>
public sealed class RecipeLibrary(IRecipeProvider catalogue, UserStore store)
{
    /// <summary>A guest, a null id, gets the catalogue alone and no query is made.</summary>
    public async Task<IReadOnlyList<Recipe>> GetAsync(string? userId)
    {
        var shared = await catalogue.GetRecipesAsync();
        return userId == null ? shared : [.. shared, .. await store.GetOwnRecipesAsync(userId)];
    }
}
