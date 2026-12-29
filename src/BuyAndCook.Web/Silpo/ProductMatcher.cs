using System.Globalization;
using System.Text.RegularExpressions;

namespace BuyAndCook.Web.Silpo;

public sealed record SilpoProduct(
    string Id,
    string Name,
    decimal Price,
    decimal Stock,
    bool Available,
    bool Weighted,
    decimal Step,
    string? PackSize,
    string CompanyId,
    string BranchId);

/// <summary>Quantity is packs, or kilograms for weighted goods. QuantityIsGuess means the pack size could not be compared.</summary>
public sealed record ProductChoice(SilpoProduct Product, decimal Quantity, bool QuantityIsGuess)
{
    /// <summary>Set when the ingredient itself is not sold here and this is a stand-in.</summary>
    public string? SubstituteName { get; init; }

    public decimal Cost => Math.Round(Product.Price * Quantity, 2);
}

public static class ProductMatcher
{
    private static readonly string[] NeverIngredient = { "gerber", "hipp", "дитяч", "корм", "собак", "котів", "шампун", "мило" };

    private static readonly string[] Processed =
    {
        "пюре", "сік", "консерв", "стерил", "марин", "гранул", "суш", "заморож", "чипс", "чіпс", "снек",
        "салат", "запік", "суп", "соус", "брускет", "смаком", "напій", "начинк"
    };

    private static readonly Regex PackPattern = new(@"^\s*(\d+(?:[.,]\d+)?)\s*(кг|г|мл|л|шт)\.?\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Suitable products, best first. Empty when nothing in the results is really this ingredient.</summary>
    public static IReadOnlyList<ProductChoice> Rank(IngredientNeed need, IEnumerable<SilpoProduct> products)
    {
        var rule = need.Rule;
        return products
            .Where(product => product.Available && product.Price > 0 && product.Id != "" && product.CompanyId != "" && product.BranchId != "")
            .Select(product => (product, words: IngredientNeeds.SplitWords(product.Name)))
            .Where(entry => rule.Must.All(term => Matches(entry.words, term))
                && !NeverIngredient.Any(term => Matches(entry.words, term))
                && !(rule.Not ?? Array.Empty<string>()).Any(term => Matches(entry.words, term)))
            .Select(entry => (entry.words, choice: Choose(need, entry.product)))
            .Where(entry => entry.choice.Product.Stock >= entry.choice.Quantity)
            .OrderByDescending(entry => rule.Prefer == null || rule.Prefer.Any(term => Matches(entry.words, term)))
            .ThenByDescending(entry => rule.Must.Length == 0 || Matches(entry.words.Take(2).ToList(), rule.Must[0]))
            .ThenBy(entry => Processed.Any(term => Matches(entry.words, term) && !IngredientNeeds.SplitWords(rule.Query).Any(word => word.StartsWith(term))))
            .ThenBy(entry => entry.choice.QuantityIsGuess)
            .ThenBy(entry => entry.choice.Cost)
            .Select(entry => entry.choice)
            .Take(6)
            .ToList();
    }

    private static ProductChoice Choose(IngredientNeed need, SilpoProduct product)
    {
        if (product.Weighted)
        {
            var step = product.Step > 0 ? product.Step : 0.1m;
            return need is { InPieces: false, Amount: { } grams }
                ? new ProductChoice(product, Math.Max(1, Math.Ceiling(grams / 1000 / step)) * step, false)
                : new ProductChoice(product, step, true);
        }

        var pack = PackPattern.Match(product.PackSize ?? string.Empty);
        if (need.Amount is not { } amount || !pack.Success)
        {
            return new ProductChoice(product, 1, true);
        }

        var size = decimal.Parse(pack.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        var unit = pack.Groups[2].Value.ToLowerInvariant();
        if (unit is "кг" or "л")
        {
            size *= 1000;
        }

        if (unit == "шт" && !need.InPieces)
        {
            if (need.Rule.PackPieceGrams is not { } pieceGrams)
            {
                return new ProductChoice(product, 1, true);
            }

            size *= pieceGrams;
        }
        else if (unit != "шт" && need.InPieces)
        {
            return new ProductChoice(product, 1, true);
        }

        return size > 0
            ? new ProductChoice(product, Math.Max(1, Math.Ceiling(amount / size)), false)
            : new ProductChoice(product, 1, true);
    }

    private static bool Matches(IReadOnlyList<string> words, string term) => term.Split('|').Any(option =>
        option.StartsWith('=')
            ? words.Contains(option[1..])
            : words.Any(word => word.StartsWith(option, StringComparison.Ordinal)));
}
