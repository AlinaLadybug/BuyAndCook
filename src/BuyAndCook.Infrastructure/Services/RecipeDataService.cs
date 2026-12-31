using System.IO;
using System.Text.Json;
using BuyAndCook.Application.Abstractions;
using BuyAndCook.Domain.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BuyAndCook.Infrastructure.Services
{
    public class RecipeDataService : IRecipeProvider, IMenuProvider
    {
        private readonly IRecipeDataSource _dataSource;
        private readonly ILogger _logger;
        private readonly JsonSerializerOptions _jsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private readonly SemaphoreSlim _loading = new(1, 1);
        private RecipeData? _cache;

        public RecipeDataService(IRecipeDataSource dataSource, ILogger<RecipeDataService>? logger = null)
        {
            _dataSource = dataSource;
            _logger = (ILogger?)logger ?? NullLogger.Instance;
            _jsonOptions.Converters.Add(new MenuListConverter(_logger));
        }

        public async Task<IReadOnlyList<Recipe>> GetRecipesAsync() => (await LoadAsync()).Recipes;

        public async Task<IReadOnlyList<Menu>> GetMenusAsync() => (await LoadAsync()).Menus;

        private async Task<RecipeData> LoadAsync()
        {
            if (_cache != null)
            {
                return _cache;
            }

            await _loading.WaitAsync();
            try
            {
                if (_cache != null)
                {
                    return _cache;
                }

                using var stream = await _dataSource.OpenStreamAsync();
                var data = await JsonSerializer.DeserializeAsync<RecipeData>(stream, _jsonOptions);
                // Read as empty, every dish would be gone and a calendar change would unlist days. Not cached.
                if (data?.Recipes == null)
                {
                    throw new InvalidDataException("The recipe file has no recipes.");
                }

                data.Menus ??= new List<Menu>();

                var known = new HashSet<string>(data.Recipes.Where(r => r != null).Select(r => r.Id));
                foreach (var menu in data.Menus)
                {
                    foreach (var dish in menu.Dishes)
                    {
                        dish.Available = known.Contains(dish.RecipeId);
                        if (!dish.Available)
                        {
                            _logger.LogWarning("Menu {MenuId}: a dish has an unknown recipe.", menu.Id);
                        }
                    }
                }

                return _cache = data;
            }
            finally
            {
                _loading.Release();
            }
        }
    }
}
