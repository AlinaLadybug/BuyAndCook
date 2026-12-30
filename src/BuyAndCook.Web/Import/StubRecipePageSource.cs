using System.Text.Json;

namespace BuyAndCook.Web.Import;

/// <summary>
/// Invented pages for the browser tests (RecipeImport:UseStub, Development only). Nothing leaves the machine:
/// the path of the address picks the page.
/// </summary>
public sealed class StubRecipePageSource : IRecipePageSource
{
    public async Task<RecipeFetchResult> FetchAsync(string userId, string address, CancellationToken cancellationToken)
    {
        if (!RecipePageFetcher.TryNormalize(address, out var page))
        {
            return new(null, null, RecipeFetchError.BadAddress);
        }

        var path = page.AbsolutePath;
        if (path.StartsWith("/error/") && Enum.TryParse<RecipeFetchError>(path["/error/".Length..], out var error))
        {
            return new(null, null, error);
        }

        if (path == "/slow")
        {
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
        }

        return path switch
        {
            "/borshch" or "/slow" => new(Html(Borshch()), page, null),
            // A redirect: the final address differs from the one given.
            "/old-borshch" => new(Html(Borshch()), new Uri(page, "/borshch"), null),
            "/long" => new(Html(Long()), page, null),
            "/no-recipe" => new("<html><body>Вигадана сторінка без рецепта.</body></html>", page, null),
            _ => new(null, null, RecipeFetchError.NotFound)
        };
    }

    private static string Html(object recipe) =>
        $"""<html><head><script type="application/ld+json">{JsonSerializer.Serialize(recipe)}</script></head></html>""";

    private static Dictionary<string, object> Recipe(string name, string[] ingredients, object[] steps) => new()
    {
        ["@type"] = "Recipe",
        ["name"] = name,
        ["recipeIngredient"] = ingredients,
        ["recipeInstructions"] = steps
    };

    private static Dictionary<string, object> Borshch()
    {
        var recipe = Recipe("Вигаданий борщ &lt;b&gt;із тестів&lt;/b&gt;",
            ["2 ст. л. олії", "Буряк – 300 г", "трохи вигаданої зелені на око 2"],
            ["Наріж буряк.", "Звари борщ."]);
        recipe["author"] = "Тестовий Кухар";
        recipe["recipeYield"] = "4 порції";
        recipe["totalTime"] = "PT1H30M";
        return recipe;
    }

    // Over every limit: more lines and steps than a recipe takes, a long name, a step that cannot be read.
    private static Dictionary<string, object> Long() => Recipe(
        "Довгий " + new string('о', 250),
        [.. Enumerable.Range(1, 101).Select(i => $"Складник {i} – {i} г")],
        [1, new string('а', 2100), .. Enumerable.Range(1, 70).Select(i => (object)$"Крок {i}.")]);
}
