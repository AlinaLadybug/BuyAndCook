using BuyAndCook.Application.Abstractions;
using Microsoft.Extensions.FileProviders;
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

            var fileInfo = _environment.WebRootFileProvider.GetFileInfo("data/recipes.json");
            if (!fileInfo.Exists)
            {
                var fallbackPath = Path.Combine(AppContext.BaseDirectory, "wwwroot", "data", "recipes.json");
                if (File.Exists(fallbackPath))
                {
                    return Task.FromResult<Stream>(File.OpenRead(fallbackPath));
                }

                throw new FileNotFoundException("Recipe dataset not found.", fallbackPath);
            }

            Stream stream = File.OpenRead(fileInfo.PhysicalPath!);
            return Task.FromResult(stream);
        }
    }
}
