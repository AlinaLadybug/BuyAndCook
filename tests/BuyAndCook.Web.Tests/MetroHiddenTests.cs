using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace BuyAndCook.Web.Tests;

public sealed class MetroHiddenTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"metro-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    // No store and user in the address: the page then calls nothing at Metro.
    [Theory]
    [InlineData(false, HttpStatusCode.NotFound, "Такої сторінки немає")]
    [InlineData(true, HttpStatusCode.OK, "Cart context is missing.")]
    public async Task The_cart_page_is_there_only_with_Metro_on(bool enabled, HttpStatusCode status, string text)
    {
        using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Database:Path", _path);
            builder.UseSetting("SilpoMcp:UseStub", "true");
            builder.UseSetting("MetroApi:Enabled", enabled.ToString());
        });

        var response = await app.CreateClient().GetAsync("/metro/cart/abc");
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Equal(status, response.StatusCode);
        Assert.Contains(text, html);
        Assert.Equal(enabled, html.Contains("Metro Cart"));
    }
}
