using System.Net;
using System.Text.RegularExpressions;
using BuyAndCook.Application.Abstractions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace BuyAndCook.Web.Tests;

public sealed class ErrorPagesTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"errors-{Guid.NewGuid():N}.db");
    private readonly List<IDisposable> _apps = [];

    private WebApplicationFactory<Program> Start(string environment, Action<IServiceCollection>? services = null)
    {
        var app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("Database:Path", _path);
            builder.UseSetting("SilpoMcp:UseStub", "true");
            builder.ConfigureTestServices(services ?? (_ => { }));
        });
        _apps.Add(app);
        return app;
    }

    public void Dispose()
    {
        _apps.ForEach(app => app.Dispose());
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private static async Task<string> HtmlAsync(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private static void AssertErrorPage(string html)
    {
        Assert.Matches("<h1[^>]*>Щось пішло не так</h1>", html);
        Assert.Contains("До рецептів", html);
        Assert.Contains("Номер запиту для підтримки:", html);
        Assert.DoesNotContain("Development", html);
        Assert.DoesNotContain("boom", html);
    }

    [Theory]
    [InlineData("/nope")]
    [InlineData("/nope/deeper.png")]
    public async Task An_unknown_address_is_a_404_with_a_search(string url)
    {
        var response = await Start("Development").CreateClient().GetAsync(url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var html = await HtmlAsync(response);
        Assert.Matches("<h1[^>]*>Такої сторінки немає</h1>", html);
        Assert.Matches("<form[^>]*method=\"get\" action=\"/\"", html);
        Assert.Matches("<input[^>]*name=\"q\"", html);
        Assert.Contains("До рецептів", html);
        Assert.DoesNotContain("ui-card", html);
    }

    [Fact]
    public async Task A_failing_page_is_a_500_in_plain_words()
    {
        var app = Start("Production", services => services.AddSingleton<IGroceryProviderRegistry>(_ => throw new InvalidOperationException("boom")));

        var response = await app.CreateClient().GetAsync("/");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        AssertErrorPage(await HtmlAsync(response));
    }

    [Fact]
    public async Task A_signed_in_user_sees_the_error_page_when_the_database_is_down()
    {
        // Every request checks the account against the database, as a cookie older than 30 minutes does.
        var client = Start("Production", services => services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero))
            .CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        var page = await client.GetStringAsync("/login");
        var registered = await client.PostAsync("/account/register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["email"] = "a@example.com",
            ["password"] = "Test-password-1",
            ["__RequestVerificationToken"] = Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value
        }));
        Assert.Equal(HttpStatusCode.Redirect, registered.StatusCode);

        SqliteConnection.ClearAllPools();
        await File.WriteAllTextAsync(_path, new string('x', 4096));
        var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        AssertErrorPage(await HtmlAsync(response));
    }
}
