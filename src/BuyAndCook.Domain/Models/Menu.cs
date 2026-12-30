using System.Collections.Generic;

namespace BuyAndCook.Domain.Models
{
    // A curated, undated week of dishes.
    public class Menu
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Author { get; set; } = string.Empty;
        public List<string> Topics { get; set; } = new();
        public List<MenuDish> Dishes { get; set; } = new();
    }

    public class MenuDish
    {
        // 1 is Monday, 7 is Sunday.
        public int Day { get; set; }

        // breakfast, lunch or dinner.
        public string Meal { get; set; } = string.Empty;

        public string RecipeId { get; set; } = string.Empty;

        // False when the recipe is not in the dataset: the dish stays, so a page can say so.
        public bool Available { get; set; }
    }
}
