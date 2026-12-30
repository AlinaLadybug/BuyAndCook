using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace BuyAndCook.Web.Tests;

public sealed class SocialSignInTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"social-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _app;

    public SocialSignInTests() => _app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database:Path", _path);
        builder.UseSetting("SilpoMcp:UseStub", "true");
        builder.UseSetting("Authentication:Google:ClientId", "test-id");
        builder.UseSetting("Authentication:Google:ClientSecret", "test-secret");
        builder.ConfigureTestServices(services => services.Configure<GoogleOptions>(
            GoogleDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = new FakeGoogle(() => _email)));
    });

    public void Dispose()
    {
        _app.Dispose();
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private string _email = "cook@example.com";

    private sealed class FakeGoogle(Func<string> email) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var json = request.Method == HttpMethod.Post
                ? """{"access_token":"token","token_type":"Bearer","expires_in":3600}"""
                : $$"""{"id":"42","email":"{{email()}}","name":"Cook"}""";
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private HttpClient Client() => _app.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("https://localhost") // the correlation cookie is Secure
    });

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, Dictionary<string, string> fields)
    {
        var page = await client.GetStringAsync("/login");
        fields["__RequestVerificationToken"] = Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        return await client.PostAsync(url, new FormUrlEncodedContent(fields));
    }

    private static async Task<string> SignInWithGoogleAsync(HttpClient client)
    {
        var challenge = await PostAsync(client, "/account/external", new() { ["provider"] = "Google", ["returnUrl"] = "/silpo" });
        Assert.Equal("accounts.google.com", challenge.Headers.Location!.Host);
        var state = QueryHelpers.ParseQuery(challenge.Headers.Location.Query)["state"].ToString();
        var returned = await client.GetAsync($"/signin-google?code=code&state={Uri.EscapeDataString(state)}");
        var callback = await client.GetAsync(returned.Headers.Location);
        return callback.Headers.Location!.OriginalString;
    }

    [Fact]
    public async Task Google_sign_in_creates_an_account_once_and_reuses_it()
    {
        Assert.Contains("Увійти через Google", await Client().GetStringAsync("/login"));
        Assert.DoesNotContain("Увійти через Facebook", await Client().GetStringAsync("/login"));
        Assert.Equal("/silpo", await SignInWithGoogleAsync(Client()));
        Assert.Equal("/silpo", await SignInWithGoogleAsync(Client()));
    }

    [Fact]
    public async Task Google_sign_in_does_not_take_over_a_password_account()
    {
        var registered = await PostAsync(Client(), "/account/register", new() { ["email"] = "cook@example.com", ["password"] = "Test-password-1" });
        Assert.Equal(HttpStatusCode.Redirect, registered.StatusCode);
        var client = Client();

        Assert.Equal("/link-account", await SignInWithGoogleAsync(client));

        Assert.False(await IsSignedInAsync(client));
        Assert.Empty(await LoginsAsync());
    }

    private const string Email = "cook@example.com";
    private const string Password = "Test-password-1";

    private Task<HttpResponseMessage> RegisterAsync(HttpClient? client = null) =>
        PostAsync(client ?? Client(), "/account/register", new() { ["email"] = Email, ["password"] = Password });

    private static async Task<string> SubmitAsync(HttpClient client, string url, string password, string? email = null)
    {
        var fields = new Dictionary<string, string> { ["password"] = password };
        if (email != null)
        {
            fields["email"] = email;
        }

        return (await PostAsync(client, url, fields)).Headers.Location!.OriginalString;
    }

    private static Task<string> LinkAsync(HttpClient client, string password = Password) =>
        SubmitAsync(client, "/account/link", password);

    private static async Task<bool> IsSignedInAsync(HttpClient client) =>
        (await client.GetAsync("/set-password")).StatusCode == HttpStatusCode.OK;

    private async Task<T> UsersAsync<T>(Func<UserManager<IdentityUser>, Task<T>> work)
    {
        using var scope = _app.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>());
    }

    // The provider logins of the only account.
    private Task<IList<UserLoginInfo>> LoginsAsync() =>
        UsersAsync(async users => await users.GetLoginsAsync(Assert.Single(users.Users.ToList())));

    private Task<string> UserIdAsync() => UsersAsync(users => Task.FromResult(Assert.Single(users.Users.ToList()).Id));

    private static async Task<string> PageAsync(HttpClient client, string url) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(url));

    [Fact]
    public async Task The_password_links_Google_to_the_same_account_once()
    {
        await RegisterAsync();
        var id = await UserIdAsync();
        var client = Client();
        Assert.Equal("/link-account", await SignInWithGoogleAsync(client));
        var page = await PageAsync(client, "/link-account");
        Assert.Contains(Email, page);
        Assert.Contains("через Google", page);

        Assert.Equal("/silpo", await LinkAsync(client));

        Assert.True(await IsSignedInAsync(client));
        Assert.Equal("Google", Assert.Single(await LoginsAsync()).LoginProvider);
        Assert.Equal(id, await UserIdAsync());
        // The waiting sign-in is gone with its cookie.
        Assert.Equal("/login?error=external", await LinkAsync(client));
        Assert.Equal("/silpo", await SignInWithGoogleAsync(Client()));
        var byPassword = await PostAsync(Client(), "/account/login", new() { ["email"] = Email, ["password"] = Password });
        Assert.Equal("/", byPassword.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_wrong_password_links_nothing_and_can_be_retried()
    {
        await RegisterAsync();
        var client = Client();
        await SignInWithGoogleAsync(client);

        Assert.Equal("/link-account?error=login", await LinkAsync(client, "wrong-password"));

        Assert.False(await IsSignedInAsync(client));
        Assert.Empty(await LoginsAsync());
        var page = await PageAsync(client, "/link-account?error=login");
        Assert.Contains("role=\"alert\">Невірний email або пароль.", page);
        Assert.Equal("/silpo", await LinkAsync(client));
    }

    [Fact]
    public async Task Wrong_passwords_on_the_link_page_lock_the_account()
    {
        await RegisterAsync();
        var client = Client();
        await SignInWithGoogleAsync(client);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await LinkAsync(client, "wrong-password");
        }

        Assert.Equal("/link-account?error=login", await LinkAsync(client));
        Assert.Empty(await LoginsAsync());
    }

    [Fact]
    public async Task Without_a_waiting_sign_in_there_is_nothing_to_link()
    {
        await RegisterAsync();
        var client = Client();

        var page = await client.GetAsync("/link-account");

        Assert.Equal("/login?error=external", page.Headers.Location!.OriginalString.Replace("https://localhost", ""));
        Assert.Equal("/login?error=external", await SubmitAsync(client, "/account/link", Password, Email));
        Assert.False(await IsSignedInAsync(client));
        Assert.Empty(await LoginsAsync());
    }

    [Fact]
    public async Task An_email_in_the_form_does_not_choose_the_account()
    {
        await RegisterAsync();
        await PostAsync(Client(), "/account/register", new() { ["email"] = "other@example.com", ["password"] = "Other-password-1" });
        var client = Client();
        await SignInWithGoogleAsync(client);

        Assert.Equal("/link-account?error=login", await SubmitAsync(client, "/account/link", "Other-password-1", "other@example.com"));
        Assert.Equal("/silpo", await SubmitAsync(client, "/account/link", Password, "other@example.com"));

        Assert.Single(await UsersAsync(async users => await users.GetLoginsAsync((await users.FindByEmailAsync(Email))!)));
        Assert.Empty(await UsersAsync(async users => await users.GetLoginsAsync((await users.FindByEmailAsync("other@example.com"))!)));
    }

    [Fact]
    public async Task A_two_factor_account_is_not_linked()
    {
        await RegisterAsync();
        await UsersAsync(async users => await users.SetTwoFactorEnabledAsync((await users.FindByEmailAsync(Email))!, true));
        var client = Client();
        await SignInWithGoogleAsync(client);

        Assert.Equal("/link-account?error=login", await LinkAsync(client));

        Assert.False(await IsSignedInAsync(client));
        Assert.Empty(await LoginsAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_linked_account_that_is_refused_never_reaches_the_link_page(bool locked)
    {
        await RegisterAsync();
        var linking = Client();
        await SignInWithGoogleAsync(linking);
        await LinkAsync(linking);
        if (locked)
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                await PostAsync(Client(), "/account/login", new() { ["email"] = Email, ["password"] = "wrong-password" });
            }
        }
        else
        {
            await UsersAsync(async users =>
            {
                var user = (await users.FindByEmailAsync(Email))!;
                await users.ResetAuthenticatorKeyAsync(user);
                return await users.SetTwoFactorEnabledAsync(user, true);
            });
        }

        var client = Client();

        Assert.Equal("/login?error=login&returnUrl=%2Fsilpo", await SignInWithGoogleAsync(client));
        // The provider's cookie is gone: the link page has nothing to wait for.
        Assert.Equal("/login?error=external", (await client.GetAsync("/link-account")).Headers.Location?.OriginalString.Replace("https://localhost", ""));
    }

    [Fact]
    public async Task A_revoked_cookie_cannot_add_a_password()
    {
        var client = Client();
        await SignInWithGoogleAsync(client);
        await UsersAsync(async users => await users.UpdateSecurityStampAsync(Assert.Single(users.Users.ToList())));

        Assert.Equal("/login?returnUrl=%2Fset-password", await SubmitAsync(client, "/account/set-password", Password));

        Assert.False(await UsersAsync(users => users.HasPasswordAsync(Assert.Single(users.Users.ToList()))));
    }

    [Fact]
    public async Task A_Google_account_gets_a_password_that_is_never_replaced()
    {
        // Every request checks the security stamp, so a session that was not renewed would end at once.
        using var app = _app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero)));
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        await SignInWithGoogleAsync(client);
        var id = await UserIdAsync();
        Assert.Contains("action=\"/account/set-password\"", await PageAsync(client, "/set-password"));

        Assert.Equal("/set-password?error=password", await SubmitAsync(client, "/account/set-password", "short"));
        Assert.Contains("щонайменше 8 символів", await PageAsync(client, "/set-password?error=password"));
        Assert.Equal("/set-password?done=1", await SubmitAsync(client, "/account/set-password", Password));

        // Still signed in although the security stamp changed.
        var done = await PageAsync(client, "/set-password?done=1");
        Assert.Contains("role=\"status\"", done);
        Assert.DoesNotContain("action=\"/account/set-password\"", done);
        Assert.Equal("/set-password", await SubmitAsync(client, "/account/set-password", "Another-password-2"));
        Assert.True(await UsersAsync(async users => await users.CheckPasswordAsync((await users.FindByIdAsync(id))!, Password)));
        Assert.Contains("вже є пароль", await PageAsync(client, "/set-password"));
        var byPassword = await PostAsync(Client(), "/account/login", new() { ["email"] = Email, ["password"] = Password });
        Assert.Equal("/", byPassword.Headers.Location!.OriginalString);
        Assert.Equal("/silpo", await SignInWithGoogleAsync(Client()));
        Assert.Equal(id, await UserIdAsync());
    }

    [Fact]
    public async Task A_guest_cannot_set_a_password()
    {
        await SignInWithGoogleAsync(Client());
        var guest = Client();

        var page = await guest.GetAsync("/set-password");

        Assert.Equal("/login?ReturnUrl=%2Fset-password", page.Headers.Location!.OriginalString.Replace("https://localhost", ""));
        Assert.Equal("/login?returnUrl=%2Fset-password", await SubmitAsync(guest, "/account/set-password", Password));
        Assert.False(await UsersAsync(users => users.HasPasswordAsync(Assert.Single(users.Users.ToList()))));
    }

    [Theory]
    [InlineData("/account/link", "/link-account")]
    [InlineData("/account/set-password", "/set-password")]
    public async Task The_rate_limit_answers_on_the_forms_own_page(string url, string page)
    {
        var passwordAccount = url == "/account/link";
        if (passwordAccount)
        {
            await RegisterAsync();
        }

        // The Google challenge is the first post under the limit, the form the second.
        using var app = _app.WithWebHostBuilder(builder => builder.UseSetting("RateLimits:AuthPerMinute", "2"));
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        await SignInWithGoogleAsync(client);
        await SubmitAsync(client, url, "short");

        Assert.Equal($"{page}?error=limit", await SubmitAsync(client, url, Password));
        Assert.Contains("Забагато спроб", await PageAsync(client, $"{page}?error=limit"));
    }

    [Fact]
    public async Task A_refused_Google_address_is_not_called_registered()
    {
        _email = "o'cook@example.com";

        Assert.Equal("/login?error=email-external&returnUrl=%2Fsilpo", await SignInWithGoogleAsync(Client()));
    }

    // The place of the message follows from the address alone, so a refresh does not move it.
    [Theory]
    [InlineData("login", "/account/login")]
    [InlineData("limit-login", "/account/login")]
    [InlineData("register", "/account/register")]
    [InlineData("email", "/account/register")]
    [InlineData("exists", "/account/register")]
    [InlineData("limit-register", "/account/register")]
    [InlineData("external", "/account/external")]
    [InlineData("exists-external", "/account/external")]
    [InlineData("email-external", "/account/external")]
    [InlineData("limit-external", "/account/external")]
    [InlineData("limit", null)]
    [InlineData("limit-unknown", null)]
    public async Task The_message_is_next_to_the_form_the_address_names(string error, string? form)
    {
        var html = await Client().GetStringAsync($"/login?error={error}");

        var alert = Assert.Single(Regex.Matches(html, "role=\"alert\"")).Index;
        var before = Regex.Matches(html[..alert], "<form [^>]*action=\"([^\"]+)\"");
        var after = Regex.Match(html[alert..], "action=\"([^\"]+)\"").Groups[1].Value;
        if (form == null)
        {
            Assert.Empty(before);
        }
        else if (form == "/account/external")
        {
            // Inside the social form; the two email forms put it above their own.
            Assert.Equal(form, before[^1].Groups[1].Value);
        }
        else
        {
            Assert.Equal(form, after);
        }
    }

    [Fact]
    public async Task Cancelling_at_the_provider_returns_to_the_login_page()
    {
        var client = Client();
        var challenge = await PostAsync(client, "/account/external", new() { ["provider"] = "Google" });
        var state = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query)["state"].ToString();
        var returned = await client.GetAsync($"/signin-google?error=access_denied&state={Uri.EscapeDataString(state)}");
        Assert.Equal("/login?error=external", returned.Headers.Location!.OriginalString);
    }
}
