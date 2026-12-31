using System.Net;
using System.Text.RegularExpressions;
using BuyAndCook.Web.Components.Pages;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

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
        // Password reset is off here; the developer's own secrets must not turn it on.
        builder.UseSetting("Email:BrevoApiKey", "");
        builder.UseSetting("Email:UseStub", "false");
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
        foreach (var heading in new[] { "Як знайти рецепт", "Готові меню", "Коли потрібен акаунт", "План і календар", "Список покупок", "Кошик Сільпо", "Звідки рецепти", "Написати в підтримку" })
        {
            Assert.Matches($"<h2[^>]*>{heading}</h2>", html);
        }

        Assert.Matches("<h1[^>]*>Допомога</h1>", html);
        Assert.Contains("Увійти", html);
        Assert.DoesNotContain("Вийти", html);
    }

    [Fact]
    public async Task Without_a_circuit_every_section_is_shown_and_the_search_waits()
    {
        var html = WebUtility.HtmlDecode(await _app.CreateClient().GetStringAsync("/help"));

        Assert.Matches("<input id=\"ui-help-search\"[^>]* disabled", html);
        Assert.Equal(10, Regex.Matches(html, "<section[ >]").Count);
        Assert.DoesNotMatch("<section[^>]* hidden", html);
    }

    [Theory]
    [InlineData("забула пароль", "Не вдається увійти")]
    [InlineData("не пам'ятаю пароль", "Не вдається увійти")]
    [InlineData("не пам’ятаю пароль", "Не вдається увійти")]
    [InlineData("забутий пароль", "Не вдається увійти")]
    [InlineData("не можу увійти", "Не вдається увійти")]
    [InlineData("заблоковано", "Не вдається увійти")]
    [InlineData("новий пароль", "Не вдається увійти")]
    [InlineData("пароль", "Не вдається увійти")]
    [InlineData("збережені", "Коли потрібен акаунт")]
    [InlineData("покупки", "Список покупок")]
    [InlineData("порцій", "План і календар")]
    [InlineData("страви", "Як знайти рецепт", "Готові меню", "План і календар")]
    [InlineData("продуктів", "Як знайти рецепт", "Список покупок", "Кошик Сільпо")]
    [InlineData("як додати рецепт", "Свої рецепти")]
    [InlineData("додати свій рецепт", "Свої рецепти")]
    [InlineData("свій рецепт", "Свої рецепти")]
    [InlineData("меню на тиждень", "Готові меню")]
    [InlineData("оплатити", "Кошик Сільпо")]
    [InlineData("куплені", "Кошик Сільпо")]
    [InlineData("столові ложки", "Список покупок")]
    [InlineData("пошта", "Коли потрібен акаунт", "Не вдається увійти")]
    [InlineData("змінити email", "Коли потрібен акаунт")]
    [InlineData("профіль", "Коли потрібен акаунт")]
    [InlineData("тижня", "Готові меню")]
    [InlineData("ложок", "Список покупок")]
    [InlineData("«пароль»", "Не вдається увійти")]
    [InlineData("\"пароль\"?!", "Не вдається увійти")]
    [InlineData("збережені рецепти", "Коли потрібен акаунт")]
    [InlineData("додати в календар", "Готові меню", "План і календар")]
    [InlineData("зберегти рецепт", "Свої рецепти")]
    [InlineData("не можу зайти", "Не вдається увійти")]
    [InlineData("скинути пароль", "Не вдається увійти")]
    [InlineData("підтримка", "Написати в підтримку")]
    [InlineData("контакти", "Написати в підтримку")]
    [InlineData("помилка", "Написати в підтримку")]
    [InlineData("є питання", "Написати в підтримку")]
    [InlineData("не працює", "Написати в підтримку")]
    [InlineData("написати листа", "Написати в підтримку")]
    [InlineData("email", "Коли потрібен акаунт", "Не вдається увійти", "Написати в підтримку")]
    [InlineData("абракадабра")]
    [InlineData("як абракадабра")]
    public void An_everyday_query_finds_its_sections(string query, params string[] titles) =>
        Assert.Equal(titles, HelpPage.AllTopics([], reset: true).Where(topic => HelpPage.Matches(topic, query)).Select(topic => topic.Title));

    [Theory]
    [InlineData("?!")]
    [InlineData("-")]
    [InlineData("--- ( ) : ; … '")]
    public void Punctuation_alone_is_an_empty_query(string query) =>
        Assert.All(HelpPage.AllTopics([], reset: true), topic => Assert.True(HelpPage.Matches(topic, query)));

    [Theory]
    [InlineData("додати пароль")]
    [InlineData("увійти через Google")]
    public void With_a_provider_the_sign_in_help_is_found_by_its_actions(string query) =>
        Assert.Equal(["Не вдається увійти"], HelpPage.AllTopics(["Google"], reset: true).Where(topic => HelpPage.Matches(topic, query)).Select(topic => topic.Title));

    private async Task<string> SignInHelpAsync(Action<IWebHostBuilder> configure)
    {
        using var app = _app.WithWebHostBuilder(configure);
        var html = WebUtility.HtmlDecode(await app.CreateClient().GetStringAsync("/help"));
        var section = Regex.Match(html, "<section id=\"vhid\".*?</section>", RegexOptions.Singleline).Value;
        Assert.Matches("<h2[^>]*>Не вдається увійти</h2>", section);
        Assert.Contains("Відновити забутий пароль поки що не можна.", section);
        Assert.Contains("вхід блокується на 5 хвилин", section);
        return section;
    }

    private static void Providers(IWebHostBuilder builder, string google, string facebook)
    {
        // Set both ways, so the developer's own secrets do not change the result.
        builder.UseSetting("Authentication:Google:ClientId", google);
        builder.UseSetting("Authentication:Google:ClientSecret", google);
        builder.UseSetting("Authentication:Facebook:AppId", facebook);
        builder.UseSetting("Authentication:Facebook:AppSecret", facebook);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("test", "")]
    [InlineData("", "test")]
    [InlineData("test", "test")]
    public async Task The_sign_in_help_names_only_the_configured_providers(string google, string facebook)
    {
        var section = await SignInHelpAsync(builder => Providers(builder, google, facebook));

        Assert.Contains("email і пароль", section);
        Assert.Equal(google != "" || facebook != "", section.Contains("href=\"/set-password\""));
        Assert.Equal(google != "", section.Contains("Увійти через Google"));
        Assert.Equal(facebook != "", section.Contains("Увійти через Facebook"));
        Assert.Equal(google != "", section.Contains("Google"));
        Assert.Equal(facebook != "", section.Contains("Facebook"));
    }

    [Fact]
    public async Task The_sign_in_help_opens_when_the_provider_lookup_fails()
    {
        var section = await SignInHelpAsync(builder =>
        {
            Providers(builder, "test", "test");
            builder.ConfigureTestServices(services => services.AddSingleton<IAuthenticationSchemeProvider, BrokenSchemeList>());
        });

        Assert.Contains("Не вдалося перевірити доступні способи входу.", section);
        Assert.DoesNotContain("Google", section);
        Assert.DoesNotContain("Facebook", section);
        Assert.DoesNotContain("один спосіб", section);
    }

    // Only the list of all schemes fails: the authentication middleware does not ask for it.
    private sealed class BrokenSchemeList(IOptions<AuthenticationOptions> options) : AuthenticationSchemeProvider(options)
    {
        public override Task<IEnumerable<AuthenticationScheme>> GetAllSchemesAsync() =>
            throw new InvalidOperationException("broken");
    }
}
