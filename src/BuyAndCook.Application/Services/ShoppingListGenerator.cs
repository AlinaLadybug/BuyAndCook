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
            GenerateShoppingList(recipes.Select(recipe => (recipe, (int?)null)));

        /// <summary>Each dish with the servings it is bought for; none for the whole recipe.</summary>
        public List<Ingredient> GenerateShoppingList(IEnumerable<(Recipe Recipe, int? Servings)> dishes) =>
            GenerateWithSources(dishes).Select(line => line.Item).ToList();

        /// <summary>
        /// What stays the same about a line while the list changes: the product and the unit it is summed in.
        /// A line shown in кг has the same key as the same line shown in г.
        /// </summary>
        public static (string Product, string Unit) KeyOf(Ingredient line) =>
            (Normalize((line.Name ?? string.Empty).Trim()), Normalize(BaseUnitOf(line).Unit));

        /// <summary>The amount of a line in the unit of its key; 0 when unknown.</summary>
        public static double BaseQuantityOf(Ingredient line) =>
            (double)((decimal)line.Quantity * BaseUnitOf(line).Factor);

        private static (string Unit, decimal Factor) BaseUnitOf(Ingredient line) =>
            BaseUnit((line.Unit ?? string.Empty).Trim(), line.Quantity > 0);

        public List<(Ingredient Item, List<Recipe> Recipes)> GenerateWithSources(IEnumerable<Recipe> recipes) =>
            GenerateWithSources(recipes.Select(recipe => (recipe, (int?)null)));

        /// <summary>The shopping list, each line with the recipes it is for. The recipes are not changed.</summary>
        public List<(Ingredient Item, List<Recipe> Recipes)> GenerateWithSources(IEnumerable<(Recipe Recipe, int? Servings)> dishes)
        {
            var lines = new Dictionary<(string Product, string Unit), Line>();

            foreach (var (recipe, chosen) in dishes)
            {
                // A recipe that does not tell its servings is counted whole: they are never guessed.
                var written = chosen != null && recipe.Servings is > 0 ? recipe.Servings.Value : 0;
                foreach (var ingredient in recipe.Ingredients)
                {
                    var name = (ingredient.Name ?? string.Empty).Trim();
                    var (unit, factor) = BaseUnitOf(ingredient);
                    var key = KeyOf(ingredient);
                    if (!lines.TryGetValue(key, out var line))
                    {
                        lines[key] = line = new Line(name, unit);
                    }

                    // Decimal: no floating-point noise in the sums.
                    var quantity = (decimal)ingredient.Quantity * factor;
                    line.Quantity += written > 0 ? ServingsScale.Exact(quantity, written, chosen!.Value) : quantity;
                    line.Recipes.Add(recipe);
                }
            }

            // An unknown amount (0) is covered by a known amount of the same ingredient.
            var known = lines.Where(line => line.Value.Quantity > 0).ToLookup(line => line.Key.Product, line => line.Value);
            foreach (var (key, line) in lines)
            {
                if (line.Quantity <= 0)
                {
                    foreach (var covering in known[key.Product])
                    {
                        covering.Recipes.UnionWith(line.Recipes);
                    }
                }
            }

            return lines
                .Where(line => line.Value.Quantity > 0 || !known.Contains(line.Key.Product))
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
                // Thirds of different dishes add up to 0.999…: without the rounding that is not yet 1 кг of 1000 г.
                var (quantity, unit) = (Math.Round(Quantity, 12), _unit);
                if (quantity >= 1000 && unit is "г" or "мл")
                {
                    (quantity, unit) = (quantity / 1000, unit == "г" ? "кг" : "л");
                }
                else if (quantity > 0)
                {
                    // The form fits the number as it is shown.
                    unit = UnitFor(unit, ServingsScale.Show(quantity).Shown);
                }

                return new Ingredient(_name, (double)quantity, unit);
            }
        }

        /// <summary>The form of a counted unit that fits the number; any other unit as it is.</summary>
        public static string UnitFor(string unit, decimal shown)
        {
            var lower = unit.Trim().ToLowerInvariant();
            if (CountedUnits.FirstOrDefault(forms => forms.Contains(lower)) is not { } forms)
            {
                return unit;
            }

            return forms[shown % 1 != 0 ? 3 : (shown % 10, shown % 100) switch
            {
                (1, not 11) => 0,
                ( >= 2 and <= 4, < 12 or > 14) => 1,
                _ => 2
            }];
        }

        public string FormatShoppingList(List<Ingredient> ingredients)
        {
            return string.Join("\n", ingredients.Select(i => i.ToString()));
        }
    }
} 
