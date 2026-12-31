using System.Collections.Generic;

namespace BuyAndCook.Domain.Models
{
    public class RecipeData
    {
        // No default: a file without the field must be told apart from an empty catalogue.
        public List<Recipe> Recipes { get; set; } = null!;
        public List<Menu> Menus { get; set; } = new();
    }
}
