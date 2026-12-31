namespace BuyAndCook.Web.Import;

/// <summary>Where the page of an import comes from: <see cref="RecipePageFetcher"/>, or invented pages in the tests.</summary>
public interface IRecipePageSource
{
    Task<RecipeFetchResult> FetchAsync(string userId, string address, CancellationToken cancellationToken);
}
