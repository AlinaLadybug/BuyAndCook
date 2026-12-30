using System;
using BuyAndCook.Domain.Models;

namespace BuyAndCook.Application.Services
{
    public static class ServingsScale
    {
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

            // Multiply first: a third of three is then exactly one.
            var exact = (decimal)ingredient.Quantity * chosen / written;
            var shown = Math.Round(exact, 2, MidpointRounding.AwayFromZero);
            var mark = shown == exact ? string.Empty : "≈";
            // A small amount never turns into nothing.
            if (shown == 0)
            {
                (mark, shown) = ("менше ", 0.01m);
            }

            return (mark, new Ingredient(ingredient.Name, (double)shown, ShoppingListGenerator.UnitFor(ingredient.Unit, shown)));
        }
    }
}
