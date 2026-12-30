using System;
using System.Collections.Generic;
using System.Linq;
using BuyAndCook.Domain.Models;

namespace BuyAndCook.Application.Services
{
    public class ShoppingListGenerator
    {
        // The forms of one counted unit: for 1, for 2-4, for 5 and more, for a fraction.
        private static readonly string[][] CountedUnits =
        {
            new[] { "зубчик", "зубчики", "зубчиків", "зубчика" },
            new[] { "щіпка", "щіпки", "щіпок", "щіпки" },
            new[] { "пучок", "пучки", "пучків", "пучка" },
            new[] { "банка", "банки", "банок", "банки" },
            new[] { "головка", "головки", "головок", "головки" },
            new[] { "пакетик", "пакетики", "пакетиків", "пакетика" },
        };

        public List<Ingredient> GenerateShoppingList(IEnumerable<Recipe> recipes) =>
            GenerateWithSources(recipes).Select(line => line.Item).ToList();

        /// <summary>The shopping list, each line with the recipes it is for. The recipes are not changed.</summary>
        public List<(Ingredient Item, List<Recipe> Recipes)> GenerateWithSources(IEnumerable<Recipe> recipes)
        {
            var lines = new Dictionary<(string Name, string Unit), Line>();

            foreach (var recipe in recipes)
            {
                foreach (var ingredient in recipe.Ingredients)
                {
                    var name = (ingredient.Name ?? string.Empty).Trim();
                    var (unit, factor) = BaseUnit((ingredient.Unit ?? string.Empty).Trim(), ingredient.Quantity > 0);
                    var key = (Normalize(name), Normalize(unit));
                    if (!lines.TryGetValue(key, out var line))
                    {
                        lines[key] = line = new Line(name, unit);
                    }

                    // Decimal: no floating-point noise in the sums.
                    line.Quantity += (decimal)ingredient.Quantity * factor;
                    line.Recipes.Add(recipe);
                }
            }

            // An unknown amount (0) is covered by a known amount of the same ingredient.
            var known = lines.Where(line => line.Value.Quantity > 0).ToLookup(line => line.Key.Name, line => line.Value);
            foreach (var (key, line) in lines)
            {
                if (line.Quantity <= 0)
                {
                    foreach (var covering in known[key.Name])
                    {
                        covering.Recipes.UnionWith(line.Recipes);
                    }
                }
            }

            return lines
                .Where(line => line.Value.Quantity > 0 || !known.Contains(line.Key.Name))
                .Select(line => (line.Value.ToIngredient(), line.Value.Recipes.ToList()))
                .ToList();
        }

        private static string Normalize(string text) =>
            text.ToLowerInvariant().Replace('’', '\'').Replace('ʼ', '\'').Replace('‘', '\'').Replace('`', '\'');

        // The unit the amounts are summed in, and how many of it one of the given unit is.
        // An unknown amount keeps its unit: there is nothing to convert.
        private static (string Unit, decimal Factor) BaseUnit(string unit, bool known)
        {
            var lower = unit.ToLowerInvariant();
            return lower switch
            {
                "г" or "мл" => (lower, 1),
                "кг" => known ? ("г", 1000) : (lower, 1),
                "л" => known ? ("мл", 1000) : (lower, 1),
                _ => (CountedUnits.FirstOrDefault(forms => forms.Contains(lower))?[0] ?? unit, 1)
            };
        }

        private sealed class Line
        {
            private readonly string _name;
            private readonly string _unit;

            public Line(string name, string unit) => (_name, _unit) = (name, unit);

            public decimal Quantity { get; set; }

            // Recipes compare by reference: one recipe is named once, however often it uses the product.
            public HashSet<Recipe> Recipes { get; } = new();

            public Ingredient ToIngredient()
            {
                var (quantity, unit) = (Quantity, _unit);
                if (quantity >= 1000 && unit is "г" or "мл")
                {
                    (quantity, unit) = (quantity / 1000, unit == "г" ? "кг" : "л");
                }
                else if (quantity > 0 && CountedUnits.FirstOrDefault(forms => forms[0] == unit) is { } forms)
                {
                    // The form fits the number as it is shown: at most two decimals.
                    var shown = Math.Round(quantity, 2, MidpointRounding.AwayFromZero);
                    unit = forms[shown % 1 != 0 ? 3 : (shown % 10, shown % 100) switch
                    {
                        (1, not 11) => 0,
                        ( >= 2 and <= 4, < 12 or > 14) => 1,
                        _ => 2
                    }];
                }

                return new Ingredient(_name, (double)quantity, unit);
            }
        }

        public string FormatShoppingList(List<Ingredient> ingredients)
        {
            return string.Join("\n", ingredients.Select(i => i.ToString()));
        }
    }
} 
