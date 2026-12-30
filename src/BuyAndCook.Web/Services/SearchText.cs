namespace BuyAndCook.Web.Services;

public static class SearchText
{
    /// <summary>One apostrophe for all the ways it is typed, so that a search finds each of them.</summary>
    public static string Plain(string text) => text.Replace('’', '\'').Replace('ʼ', '\'').Replace('`', '\'');
}
