using BuyAndCook.Domain.Models;

namespace BuyAndCook.Web.Services;

/// <summary>The categories, the time limits and the search of the recipe page.</summary>
public static class RecipeSearch
{
    internal static readonly int[] TimeLimits = { 30, 60, 120 }; // minutes

    internal sealed record Category(string? Key, string Name, Func<Recipe, bool> Matches); // Key: in the address

    internal static readonly Category AllCategory = new(null, "Усі", _ => true);

    internal static readonly Category[] CategoryTable =
    {
        AllCategory,
        new("soups", "Супи", r => Has(r.Name, "борщ", "капусняк", "куліш", "суп", "бограч")),
        new("dough", "Тісто", r => Has(r.Name, "вареник", "пампуш", "налисник", "млинц", "пиріг", "пиріж", "корж", "галушк", "тісто", "хліб", "паляниц")),
        new("potato", "Картопля", r => Has(r.Name, "картопл") || r.Ingredients.Any(i => Has(i.Name, "картопл"))),
        new("vegetables", "Овочі", r => Has(r.Name, "салат", "меживо", "капустян", "голубц", "ікра", "буряк")),
    };

    internal static int? ParseTime(string? value) =>
        TimeLimits.Where(limit => limit.ToString() == value).Cast<int?>().FirstOrDefault();

    // The search, the time limit and the author together. A recipe without a stated time passes no limit.
    public static bool Matches(Recipe recipe, string query, int? limit, string? author = null)
    {
        query = SearchText.Plain(query.Trim());
        return (query.Length == 0 || Has(SearchText.Plain(recipe.Name), query) || recipe.Ingredients.Any(i => Has(SearchText.Plain(i.Name), query)))
            && (author == null || string.Equals(SearchText.Plain(recipe.Author?.Trim() ?? string.Empty), SearchText.Plain(author), StringComparison.OrdinalIgnoreCase))
            && (limit == null || (recipe.TotalMinutes is > 0 && recipe.TotalMinutes <= limit));
    }

    // The same dish all day: with a photo when there is one; short names fit the big heading.
    internal static Recipe? DishOfTheDay(List<Recipe> recipes)
    {
        var withPhoto = recipes.Where(r => !string.IsNullOrWhiteSpace(r.ImageUrl)).ToList();
        var shortNames = withPhoto.Where(r => r.Name.Length <= 24).ToList();
        var candidates = shortNames.Count > 0 ? shortNames : withPhoto;
        if (candidates.Count == 0)
        {
            candidates = recipes;
        }

        return candidates.Count == 0 ? null : candidates[DateOnly.FromDateTime(DateTime.Now).DayNumber % candidates.Count];
    }

    internal static bool Has(string text, params string[] words) =>
        words.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
}
