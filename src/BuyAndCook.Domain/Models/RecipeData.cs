using System.Collections.Generic;

namespace BuyAndCook.Domain.Models
{
    public class RecipeData
    {
        public List<Recipe> Recipes { get; set; } = new();
        public List<Menu> Menus { get; set; } = new();
    }
}
