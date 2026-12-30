using System;
using BuyAndCook.Domain.Models;

namespace BuyAndCook.Application.Services
{
    public static class ServingsScale
    {
        // Multiply first: a third of three is then exactly one.
        public static decimal Exact(decimal quantity, int written, int chosen) => quantity * chosen / written;

        /// <summary>A known, positive amount as it is shown, with the mark that goes before it.</summary>
        public static (string Mark, decimal Shown) Show(decimal exact)
        {
            var shown = Math.Round(exact, 2, MidpointRounding.AwayFromZero);
            // A small amount never turns into nothing.
            return shown == 0 ? ("менше ", 0.01m) : (shown == exact ? string.Empty : "≈", shown);
        }

        /// <summary>
        /// An ingredient of a recipe for <paramref name="written"/> servings, for <paramref name="chosen"/> of them.
        /// Always call it with the ingredient as written. The unit is never converted. The mark goes before
        /// the amount and says that the shown number, at most two decimals, is not the exact one.
        /// </summary>
        public static (string Mark, Ingredient Item) Scale(Ingredient ingredient, int written, int chosen)
        {
            // 0 means the amount is unknown: there is nothing to recalculate.
            if (written == chosen || ingredient.Quantity <= 0)
            {
                return (string.Empty, ingredient);
            }

            var (mark, shown) = Show(Exact((decimal)ingredient.Quantity, written, chosen));
            return (mark, new Ingredient(ingredient.Name, (double)shown, ShoppingListGenerator.UnitFor(ingredient.Unit, shown)));
        }
    }
}
