using BuyAndCook.Application.Abstractions;
using System.IO;

namespace BuyAndCook.Web.Services
{
    public class WebRecipeDataSource : IRecipeDataSource
    {
        private readonly IWebHostEnvironment _environment;

        private readonly string? _path;

        public WebRecipeDataSource(IWebHostEnvironment environment, IConfiguration configuration)
        {
            _environment = environment;
            _path = configuration["Recipes:Path"];
        }

        public Task<Stream> OpenStreamAsync()
        {
            // A configured file that is missing is an error, never a silent fall back to the samples.
            if (!string.IsNullOrWhiteSpace(_path))
            {
                return Task.FromResult<Stream>(File.OpenRead(Path.GetFullPath(_path, _environment.ContentRootPath)));
            }

            return Task.FromResult<Stream>(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "data", "recipes.json")));
        }
    }
}
