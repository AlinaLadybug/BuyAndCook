using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using BuyAndCook.Application.Abstractions;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Data;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BuyAndCook.Web.Tests;

public sealed class LoginIntentTests : IDisposable
{
    private const string Email = "cook@example.com";
    private const string Password = "Test-password-1";
    private const string Recipe = "plov-pork";
    private const string Catalogue = "/?recipe=plov-pork";
    private const string Intent = "returnUrl=%2F%3Frecipe%3Dplov-pork&add=plov-pork";

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"intent-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _app;

    public LoginIntentTests() => _app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database:Path", _path);
        builder.UseSetting("SilpoMcp:UseStub", "true");
        builder.UseSetting("Authentication:Google:ClientId", "test-id");
        builder.UseSetting("Authentication:Google:ClientSecret", "test-secret");
        builder.ConfigureTestServices(services => services.Configure<GoogleOptions>(
            GoogleDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = new FakeGoogle()));
    });

    public void Dispose()
    {
        _app.Dispose();
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private sealed class NoRecipes : IRecipeProvider
    {
        public Task<IReadOnlyList<Recipe>> GetRecipesAsync() => throw new IOException("no recipes");
    }

    private sealed class FakeGoogle(HttpStatusCode userInfo = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var json = request.Method == HttpMethod.Post
                ? """{"access_token":"token","token_type":"Bearer","expires_in":3600}"""
                : """{"id":"42","email":"cook@example.com","name":"Cook"}""";
            return Task.FromResult(new HttpResponseMessage(request.Method == HttpMethod.Post ? HttpStatusCode.OK : userInfo) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private static HttpClient Client(WebApplicationFactory<Program> app) => app.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("https://localhost") // the correlation cookie is Secure
    });

    private HttpClient Client() => Client(_app);

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, Dictionary<string, string> fields)
    {
        var page = await client.GetStringAsync("/login");
        fields["__RequestVerificationToken"] = Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        return await client.PostAsync(url, new FormUrlEncodedContent(fields));
    }

    private static Dictionary<string, string> Fields(string? add = Recipe, string returnUrl = Catalogue, string password = Password)
    {
        var fields = new Dictionary<string, string> { ["email"] = Email, ["password"] = password, ["returnUrl"] = returnUrl };
        if (add != null)
        {
            fields["add"] = add;
        }

        return fields;
    }

    private static async Task<string> SubmitAsync(HttpClient client, string url, Dictionary<string, string> fields) =>
        (await PostAsync(client, url, fields)).Headers.Location!.OriginalString;

    private static async Task<string> GoogleAsync(HttpClient client, bool cancel = false, string? add = Recipe, string? save = null)
    {
        var fields = new Dictionary<string, string> { ["provider"] = "Google", ["returnUrl"] = Catalogue };
        if (add != null)
        {
            fields["add"] = add;
        }

        if (save != null)
        {
            fields["save"] = save;
        }

        var challenge = await PostAsync(client, "/account/external", fields);
        var query = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
        Assert.DoesNotContain("add=", query["redirect_uri"].ToString());
        Assert.DoesNotContain("save=", query["redirect_uri"].ToString());
        var state = Uri.EscapeDataString(query["state"].ToString());
        var returned = await client.GetAsync($"/signin-google?{(cancel ? "error=access_denied" : "code=code")}&state={state}");
        if (cancel)
        {
            return returned.Headers.Location!.OriginalString;
        }

        Assert.DoesNotContain("add=", returned.Headers.Location!.OriginalString);
        Assert.DoesNotContain("save=", returned.Headers.Location!.OriginalString);
        return (await client.GetAsync(returned.Headers.Location)).Headers.Location!.OriginalString;
    }

    private async Task<IReadOnlyList<string>> PlanAsync()
    {
        using var scope = _app.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByNameAsync(Email);
        return await _app.Services.GetRequiredService<UserStore>().GetPlanAsync(user!.Id);
    }

    private async Task<IReadOnlyList<string>> SavedAsync()
    {
        using var scope = _app.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByNameAsync(Email);
        return await _app.Services.GetRequiredService<UserStore>().GetSavedAsync(user!.Id);
    }

    private static Dictionary<string, string> SaveFields(string? add = null, string save = Recipe, string password = Password)
    {
        var fields = Fields(add, password: password);
        fields["save"] = save;
        return fields;
    }

    private async Task<int> PlanCountAsync()
    {
        using var scope = _app.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<AppDbContext>().PlanItems.Count();
    }

    private static async Task<string> PageAsync(HttpClient client, string url) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(url));

    [Fact]
    public async Task The_login_page_names_the_recipe_and_carries_it_in_every_form()
    {
        var html = await PageAsync(Client(), $"/login?{Intent}");

        var recipes = await _app.Services.GetRequiredService<IRecipeProvider>().GetRecipesAsync();
        Assert.Contains($"Після входу додамо «{recipes.Single(r => r.Id == Recipe).Name}» у план.", html);
        Assert.Equal(3, Regex.Matches(html, $"name=\"add\" value=\"{Recipe}\"").Count);
    }

    [Fact]
    public async Task An_unknown_recipe_is_ignored()
    {
        var client = Client();
        var html = await PageAsync(client, "/login?add=no-such-recipe");
        Assert.DoesNotContain("Після входу", html);
        Assert.DoesNotContain("value=\"no-such-recipe\"", html);

        Assert.Equal($"{Catalogue}&failed=add", await SubmitAsync(client, "/account/register", Fields("no-such-recipe")));
        Assert.Empty(await PlanAsync());
    }

    [Fact]
    public async Task Registration_and_password_sign_in_add_the_recipe_once()
    {
        Assert.Equal(Catalogue, await SubmitAsync(Client(), "/account/register", Fields()));
        Assert.Equal([Recipe], await PlanAsync());
        Assert.Equal(Catalogue, await SubmitAsync(Client(), "/account/login", Fields()));
        Assert.Equal([Recipe], await PlanAsync());
    }

    [Fact]
    public async Task Password_sign_in_adds_the_recipe()
    {
        await SubmitAsync(Client(), "/account/register", Fields(add: null));
        Assert.Empty(await PlanAsync());

        Assert.Equal(Catalogue, await SubmitAsync(Client(), "/account/login", Fields()));
        Assert.Equal([Recipe], await PlanAsync());
    }

    [Fact]
    public async Task Google_sign_in_adds_the_recipe_once()
    {
        Assert.Equal(Catalogue, await GoogleAsync(Client()));
        Assert.Equal([Recipe], await PlanAsync());
        Assert.Equal(Catalogue, await GoogleAsync(Client()));
        Assert.Equal([Recipe], await PlanAsync());
    }

    [Fact]
    public async Task A_returning_Google_user_gets_the_recipe()
    {
        await GoogleAsync(Client(), add: null);
        Assert.Empty(await PlanAsync());

        Assert.Equal(Catalogue, await GoogleAsync(Client()));
        Assert.Equal([Recipe], await PlanAsync());
    }

    [Fact]
    public async Task Without_add_nothing_is_added()
    {
        await SubmitAsync(Client(), "/account/register", Fields(add: null));
        await SubmitAsync(Client(), "/account/login", Fields(add: null));

        Assert.Empty(await PlanAsync());
    }

    [Fact]
    public async Task Linking_a_provider_completes_the_guest_action()
    {
        await SubmitAsync(Client(), "/account/register", Fields(add: null));
        var client = Client();
        Assert.Equal("/link-account", await GoogleAsync(client));
        Assert.Contains($"href=\"/login?error=exists-external&{Intent}\"", await PageAsync(client, "/link-account"));

        Assert.Equal(Catalogue, await SubmitAsync(client, "/account/link", new() { ["password"] = Password }));

        Assert.Equal([Recipe], await PlanAsync());
        Assert.Equal(1, await PlanCountAsync());
    }

    [Fact]
    public async Task A_password_sign_in_drops_the_waiting_provider_sign_in()
    {
        await SubmitAsync(Client(), "/account/register", Fields(add: null));
        var client = Client();
        Assert.Equal("/link-account", await GoogleAsync(client));

        Assert.Equal(Catalogue, await SubmitAsync(client, "/account/login", Fields()));

        var page = await client.GetAsync("/link-account");
        Assert.Equal("/login?error=external", page.Headers.Location?.OriginalString.Replace("https://localhost", ""));
    }

    [Fact]
    public async Task A_wrong_password_keeps_the_action_for_the_next_try()
    {
        await SubmitAsync(Client(), "/account/register", Fields(add: null));
        var client = Client();

        var failed = await SubmitAsync(client, "/account/login", Fields(password: "wrong-password"));

        Assert.Equal($"/login?error=login&{Intent}", failed);
        Assert.Empty(await PlanAsync());
        Assert.Contains($"name=\"add\" value=\"{Recipe}\"", await PageAsync(client, failed));
        Assert.Equal(Catalogue, await SubmitAsync(client, "/account/login", Fields()));
        Assert.Equal([Recipe], await PlanAsync());
    }

    [Fact]
    public async Task Failures_without_an_action_keep_the_plain_address()
    {
        var fields = new Dictionary<string, string> { ["email"] = Email, ["password"] = "wrong-password" };
        Assert.Equal("/login?error=login", await SubmitAsync(Client(), "/account/login", fields));
    }

    [Fact]
    public async Task Registration_errors_keep_the_action()
    {
        Assert.Equal($"/login?error=register&{Intent}", await SubmitAsync(Client(), "/account/register", Fields(password: "short")));
        await SubmitAsync(Client(), "/account/register", Fields(add: null));
        Assert.Equal($"/login?error=exists&{Intent}", await SubmitAsync(Client(), "/account/register", Fields()));
        Assert.Equal("/link-account", await GoogleAsync(Client()));
        Assert.Empty(await PlanAsync());
    }

    [Fact]
    public async Task Cancelling_at_the_provider_keeps_the_action()
    {
        Assert.Equal($"/login?error=external&{Intent}", await GoogleAsync(Client(), cancel: true));
        Assert.Equal(0, await PlanCountAsync());
    }

    [Fact]
    public async Task The_rate_limit_keeps_the_action()
    {
        using var app = _app.WithWebHostBuilder(builder => builder.UseSetting("RateLimits:AuthPerMinute", "1"));
        var client = Client(app);
        await SubmitAsync(client, "/account/login", Fields(password: "wrong-password"));

        Assert.Equal($"/login?error=limit-login&{Intent}", await SubmitAsync(client, "/account/login", Fields()));
        Assert.Equal("/login?error=limit-login", await SubmitAsync(client, "/account/login",
            new() { ["email"] = Email, ["password"] = Password, ["returnUrl"] = "//evil.example" }));

        // Not a form, with the token in the header: redirected all the same.
        var token = Regex.Match(await client.GetStringAsync("/login"), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        var post = new HttpRequestMessage(HttpMethod.Post, "/account/login");
        post.Headers.Add("RequestVerificationToken", token);
        Assert.Equal("/login?error=limit", (await client.SendAsync(post)).Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("Facebook")]
    [InlineData("no-such-provider")]
    [InlineData("Identity.Application")]
    public async Task A_provider_that_is_not_configured_leads_back_to_the_login_page(string provider)
    {
        var fields = Fields();
        fields["provider"] = provider;

        Assert.Equal($"/login?error=external&{Intent}", await SubmitAsync(Client(), "/account/external", fields));
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/\t/evil.example")]
    [InlineData("/\n/evil.example")]
    [InlineData("/\r\\evil.example")]
    public async Task A_foreign_return_address_is_refused(string returnUrl)
    {
        var client = Client();

        Assert.Equal("/login?error=register", await SubmitAsync(client, "/account/register", Fields(null, returnUrl, "short")));
        Assert.Equal("/", await SubmitAsync(client, "/account/register", Fields(null, returnUrl)));
        Assert.Equal("/", await SubmitAsync(Client(), "/account/login", Fields(null, returnUrl)));
        Assert.Equal("/", GuestLink(await PageAsync(Client(), $"/login?returnUrl={Uri.EscapeDataString(returnUrl)}")));
    }

    [Theory]
    [InlineData("/", "/")]
    [InlineData(Catalogue, Catalogue)]
    [InlineData("/silpo", "/")]
    public async Task The_guest_link_leads_to_the_catalogue(string returnUrl, string expected)
    {
        var response = await Client().GetAsync($"/login?returnUrl={Uri.EscapeDataString(returnUrl)}&add={Recipe}");

        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Equal(expected, GuestLink(html));
        Assert.Matches("<a [^>]*target=\"_top\"[^>]*>Переглянути рецепти без входу</a>", html);
        Assert.DoesNotContain(response.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : [],
            cookie => cookie.StartsWith("buyandcook-user"));
        Assert.Equal(0, await PlanCountAsync());
    }

    [Fact]
    public async Task The_login_page_names_the_recipe_to_save_and_carries_it_in_every_form()
    {
        var html = await PageAsync(Client(), $"/login?save={Recipe}");

        var recipes = await _app.Services.GetRequiredService<IRecipeProvider>().GetRecipesAsync();
        Assert.Contains($"Після входу збережемо «{recipes.Single(r => r.Id == Recipe).Name}».", html);
        Assert.DoesNotContain("у план.", html);
        Assert.Equal(3, Regex.Matches(html, $"name=\"save\" value=\"{Recipe}\"").Count);
    }

    [Fact]
    public async Task Registration_and_password_sign_in_save_the_recipe_once()
    {
        Assert.Equal(Catalogue, await SubmitAsync(Client(), "/account/register", SaveFields()));
        Assert.Equal([Recipe], await SavedAsync());
        Assert.Equal(Catalogue, await SubmitAsync(Client(), "/account/login", SaveFields()));
        Assert.Equal([Recipe], await SavedAsync());
        Assert.Empty(await PlanAsync());
    }

    [Fact]
    public async Task A_returning_Google_user_gets_the_recipe_saved()
    {
        await GoogleAsync(Client(), add: null);
        Assert.Empty(await SavedAsync());

        Assert.Equal(Catalogue, await GoogleAsync(Client(), add: null, save: Recipe));
        Assert.Equal([Recipe], await SavedAsync());
    }

    [Fact]
    public async Task Failures_keep_the_recipe_to_save()
    {
        const string intent = "returnUrl=%2F%3Frecipe%3Dplov-pork&save=plov-pork";
        Assert.Equal($"/login?error=external&{intent}", await GoogleAsync(Client(), cancel: true, add: null, save: Recipe));
        await SubmitAsync(Client(), "/account/register", Fields(add: null));

        var failed = await SubmitAsync(Client(), "/account/login", SaveFields(password: "wrong-password"));

        Assert.Equal($"/login?error=login&{intent}", failed);
        Assert.Empty(await SavedAsync());

        using var app = _app.WithWebHostBuilder(builder => builder.UseSetting("RateLimits:AuthPerMinute", "1"));
        var client = Client(app);
        await SubmitAsync(client, "/account/login", SaveFields(password: "wrong-password"));
        Assert.Equal($"/login?error=limit-login&{intent}", await SubmitAsync(client, "/account/login", SaveFields()));
    }

    [Fact]
    public async Task An_unknown_recipe_to_save_is_ignored()
    {
        var client = Client();
        Assert.DoesNotContain("Після входу", await PageAsync(client, "/login?save=no-such-recipe"));

        Assert.Equal($"{Catalogue}&failed=save", await SubmitAsync(client, "/account/register", SaveFields(save: "no-such-recipe")));
        Assert.Empty(await SavedAsync());
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("PlanItems", "&failed=add")]
    [InlineData("SavedRecipes", "&failed=save")]
    public async Task Add_and_save_are_done_independently(string? brokenTable, string told)
    {
        var client = Client();
        if (brokenTable != null)
        {
            using var scope = _app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync($"DROP TABLE {brokenTable}");
        }

        Assert.Equal(Catalogue + told, await SubmitAsync(client, "/account/register", SaveFields(add: Recipe)));

        if (brokenTable != "PlanItems")
        {
            Assert.Equal([Recipe], await PlanAsync());
        }

        if (brokenTable != "SavedRecipes")
        {
            Assert.Equal([Recipe], await SavedAsync());
        }
    }

    [Fact]
    public async Task A_provider_failing_after_the_return_keeps_the_actions()
    {
        using var app = _app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.Configure<GoogleOptions>(
            GoogleDefaults.AuthenticationScheme,
            options => options.BackchannelHttpHandler = new FakeGoogle(HttpStatusCode.ServiceUnavailable))));
        var client = Client(app);
        var fields = SaveFields(add: Recipe);
        fields["provider"] = "Google";
        var challenge = await PostAsync(client, "/account/external", fields);
        var state = Uri.EscapeDataString(QueryHelpers.ParseQuery(challenge.Headers.Location!.Query)["state"].ToString());

        var returned = await client.GetAsync($"/signin-google?code=code&state={state}");

        Assert.Equal($"/login?error=external&{Intent}&save={Recipe}", returned.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task The_forms_keep_the_ids_when_the_recipes_cannot_be_loaded()
    {
        using var app = _app.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.AddSingleton<IRecipeProvider, NoRecipes>()));

        var html = await PageAsync(Client(app), $"/login?{Intent}&save={Recipe}");

        Assert.DoesNotContain("Після входу", html);
        Assert.Equal(3, Regex.Matches(html, $"name=\"add\" value=\"{Recipe}\"").Count);
        Assert.Equal(3, Regex.Matches(html, $"name=\"save\" value=\"{Recipe}\"").Count);
    }

    [Theory]
    [InlineData("/", "/?failed=add")]
    [InlineData("/#top", "/?failed=add#top")]
    [InlineData("/?q=a#top", "/?q=a&failed=add#top")]
    [InlineData("/silpo", "/silpo")]
    [InlineData("/saved?recipe=plov-pork", "/saved?recipe=plov-pork")]
    [InlineData("//evil.example", "/?failed=add")]
    public async Task Only_the_home_page_is_told_of_a_failure(string returnUrl, string expected) =>
        Assert.Equal(expected, await SubmitAsync(Client(), "/account/register", Fields("no-such-recipe", returnUrl)));

    [Fact]
    public async Task Add_wins_when_both_fail()
    {
        var fields = SaveFields(add: "no-such-recipe", save: "no-such-recipe");

        Assert.Equal($"{Catalogue}&failed=add", await SubmitAsync(Client(), "/account/register", fields));
    }

    [Fact]
    public async Task Every_way_of_signing_in_tells_of_a_failure()
    {
        using var app = _app.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.AddSingleton<IRecipeProvider, NoRecipes>()));
        const string told = $"{Catalogue}&failed=add";
        await SubmitAsync(Client(app), "/account/register", Fields(add: null));
        Assert.Equal(told, await SubmitAsync(Client(app), "/account/login", Fields()));

        var client = Client(app);
        Assert.Equal("/link-account", await GoogleAsync(client));
        Assert.Equal(told, await SubmitAsync(client, "/account/link", new() { ["password"] = Password }));

        // Linked now, so this is the returning user of the provider.
        Assert.Equal(told, await GoogleAsync(Client(app)));
    }

    [Fact]
    public async Task A_first_Google_sign_in_tells_of_a_failure() =>
        Assert.Equal($"{Catalogue}&failed=save", await GoogleAsync(Client(), add: null, save: "no-such-recipe"));

    private static string GuestLink(string html) =>
        Regex.Match(html, "<a [^>]*href=\"([^\"]*)\"[^>]*>Переглянути рецепти без входу</a>").Groups[1].Value;

    [Fact]
    public async Task A_failed_plan_write_does_not_stop_the_sign_in()
    {
        var client = Client();
        using (var scope = _app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync("DROP TABLE PlanItems");
        }

        var response = await PostAsync(client, "/account/register", Fields());

        Assert.Equal($"{Catalogue}&failed=add", response.Headers.Location!.OriginalString);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("buyandcook-user="));
    }
}
