using System.Collections.Generic;

namespace BuyAndCook.Domain.Models
{
    public class Recipe
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? ImageUrl { get; set; }
        public string SourceUrl { get; set; } = string.Empty;
        public string? Author { get; set; }

        // Null when the source does not tell.
        public int? Servings { get; set; }

        public int? TotalMinutes { get; set; }

        public List<Ingredient> Ingredients { get; set; } = new();
        public List<string> Steps { get; set; } = new();

        // Added by the person who sees it; false for the shared catalogue.
        public bool IsOwn { get; set; }

        public Recipe()
        {
        }

        public Recipe(string name)
        {
            Name = name;
        }

        public Recipe(string name, List<Ingredient> ingredients)
        {
            Name = name;
            Ingredients = ingredients;
        }
    }
}
