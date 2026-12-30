using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using BuyAndCook.Domain.Models;
using Microsoft.Extensions.Logging;

namespace BuyAndCook.Infrastructure.Services
{
    // Reads `menus` leniently: whatever is wrong there, the recipes in the same file stay readable.
    internal sealed class MenuListConverter : JsonConverter<List<Menu>>
    {
        private static readonly string[] Meals = { "breakfast", "lunch", "dinner" };

        // Ids are written by us and go into addresses as they are. \z: $ would allow a final newline.
        private static readonly Regex Id = new(@"^[a-z0-9]+(-[a-z0-9]+)*\z");

        private readonly ILogger _logger;

        public MenuListConverter(ILogger logger)
        {
            _logger = logger;
        }

        public override List<Menu> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            var menus = new List<Menu>();
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                _logger.LogWarning("Menus left out: `menus` is not an array.");
                return menus;
            }

            var index = 0;
            foreach (var element in document.RootElement.EnumerateArray())
            {
                index++;
                try
                {
                    var id = Text(element, "id");
                    var title = Text(element, "title");
                    if (id == null || title == null || !element.TryGetProperty("dishes", out var dishes) || dishes.ValueKind != JsonValueKind.Array)
                    {
                        _logger.LogWarning("Menu {MenuId} (number {Index}) left out: no id, title or dishes.", id, index);
                    }
                    else if (id.Length > 60 || !Id.IsMatch(id))
                    {
                        _logger.LogWarning("Menu {MenuId} (number {Index}) left out: bad id.", id, index);
                    }
                    else if (menus.Any(m => m.Id == id))
                    {
                        _logger.LogWarning("Menu {MenuId} (number {Index}) left out: the id is already used.", id, index);
                    }
                    else
                    {
                        menus.Add(new Menu
                        {
                            Id = id,
                            Title = title,
                            Author = Text(element, "author") ?? string.Empty,
                            Topics = Topics(element, id),
                            Dishes = Dishes(dishes, id)
                        });
                    }
                }
                catch (InvalidOperationException)
                {
                    // A string that is not valid Unicode.
                    _logger.LogWarning("Menu number {Index} left out: unreadable text.", index);
                }
            }

            return menus;
        }

        public override void Write(Utf8JsonWriter writer, List<Menu> value, JsonSerializerOptions options) =>
            throw new NotSupportedException();

        private static string? Text(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()
                : null;

        private List<string> Topics(JsonElement menu, string id)
        {
            var topics = new List<string>();
            if (!menu.TryGetProperty("topics", out var array))
            {
                return topics;
            }

            var bad = array.ValueKind != JsonValueKind.Array;
            if (!bad)
            {
                foreach (var topic in array.EnumerateArray())
                {
                    if (topic.ValueKind == JsonValueKind.String)
                    {
                        topics.Add(topic.GetString()!);
                    }
                    else
                    {
                        bad = true;
                    }
                }
            }

            if (bad)
            {
                _logger.LogWarning("Menu {MenuId}: a topic left out, not a string.", id);
            }

            return topics;
        }

        private List<MenuDish> Dishes(JsonElement array, string id)
        {
            var dishes = new List<MenuDish>();
            var index = 0;
            foreach (var element in array.EnumerateArray())
            {
                index++;
                try
                {
                    var recipeId = Text(element, "recipeId");
                    var meal = Text(element, "meal");
                    if (recipeId == null || meal == null || !Meals.Contains(meal)
                        || !element.TryGetProperty("day", out var day) || day.ValueKind != JsonValueKind.Number
                        || !day.TryGetInt32(out var number) || number < 1 || number > 7)
                    {
                        _logger.LogWarning("Menu {MenuId}: dish {Index} left out, bad day, meal or recipeId.", id, index);
                    }
                    else if (dishes.Any(d => d.RecipeId == recipeId))
                    {
                        _logger.LogWarning("Menu {MenuId}: dish {Index} left out, its recipe is already in the menu.", id, index);
                    }
                    else
                    {
                        dishes.Add(new MenuDish { Day = number, Meal = meal, RecipeId = recipeId });
                    }
                }
                catch (InvalidOperationException)
                {
                    // A string that is not valid Unicode.
                    _logger.LogWarning("Menu {MenuId}: dish {Index} left out, unreadable text.", id, index);
                }
            }

            return dishes.OrderBy(d => d.Day).ThenBy(d => Array.IndexOf(Meals, d.Meal)).ToList();
        }
    }
}
