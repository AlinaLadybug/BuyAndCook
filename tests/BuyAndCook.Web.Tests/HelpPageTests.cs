using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace BuyAndCook.Web.Tests;

public sealed class HelpPageTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"help-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _app;

    public HelpPageTests() => _app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database:Path", _path);
        builder.UseSetting("SilpoMcp:UseStub", "true");
    });

    public void Dispose()
    {
        _app.Dispose();
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    [Fact]
    public async Task A_guest_reads_the_help()
    {
        var response = await _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }).GetAsync("/help");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        foreach (var heading in new[] { "Як знайти рецепт", "Коли потрібен акаунт", "План і календар", "Список покупок", "Кошик Сільпо", "Звідки рецепти" })
        {
            Assert.Matches($"<h2[^>]*>{heading}</h2>", html);
        }

        Assert.Matches("<h1[^>]*>Допомога</h1>", html);
        Assert.Contains("Увійти", html);
        Assert.DoesNotContain("Вийти", html);
    }
}
