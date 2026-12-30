using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace BuyAndCook.Web.Tests;

public sealed class LoginPageTests : IDisposable
{
    private const string Email = "cook@example.com";
    private const string Password = "Test-password-1";

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"login-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _app;

    public LoginPageTests() => _app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database:Path", _path);
        builder.UseSetting("SilpoMcp:UseStub", "true");
        // The developer's own secrets must not turn a provider on.
        builder.UseSetting("Authentication:Google:ClientId", "");
        builder.UseSetting("Authentication:Facebook:AppId", "");
    });

    public void Dispose()
    {
        _app.Dispose();
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private static HttpClient Client(WebApplicationFactory<Program> app) =>
        app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, string password = Password, string email = Email)
    {
        var page = await client.GetStringAsync("/login");
        var response = await client.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["email"] = email,
            ["password"] = password,
            ["__RequestVerificationToken"] = Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value
        }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.DoesNotContain("cook", response.Headers.Location!.OriginalString);
        return response;
    }

    private static string? EmailCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? cookies.SingleOrDefault(cookie => cookie.StartsWith("login-email="))
            : null;

    private static string Form(string html, string action) =>
        Regex.Match(html, $"<section(?:(?!</section>).)*?action=\"{action}\".*?</section>", RegexOptions.Singleline).Value;

    // The email is in the failed form only, once, with the message next to it, and the next visit has neither.
    private static async Task AssertKeptAsync(HttpClient client, HttpResponseMessage failed, string form, string other)
    {
        var cookie = EmailCookie(failed)!;
        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=lax", cookie);
        Assert.Contains("path=/login", cookie);
        // A dot never occurs in the encrypted value, so this cannot match by chance.
        Assert.DoesNotContain("example.com", cookie[..cookie.IndexOf(';')].Split('=')[1]);

        var html = await client.GetStringAsync(failed.Headers.Location);
        Assert.Contains($"value=\"{Email}\"", Form(html, form));
        Assert.Contains("role=\"alert\"", Form(html, form));
        Assert.DoesNotContain(Email, Form(html, other));
        Assert.DoesNotContain("role=\"alert\"", Form(html, other));
        Assert.DoesNotContain(Password, html);
        Assert.DoesNotContain("wrong-password", html);
        Assert.DoesNotContain(Email, await client.GetStringAsync(failed.Headers.Location));
    }

    [Fact]
    public async Task A_failed_sign_in_keeps_the_email_once()
    {
        var client = Client(_app);
        var failed = await PostAsync(client, "/account/login", "wrong-password");

        await AssertKeptAsync(client, failed, "/account/login", "/account/register");
    }

    [Fact]
    public async Task A_failed_registration_keeps_the_email_once()
    {
        var client = Client(_app);
        var failed = await PostAsync(client, "/account/register", "short");

        await AssertKeptAsync(client, failed, "/account/register", "/account/login");
    }

    [Fact]
    public async Task A_duplicate_email_creates_no_second_account()
    {
        await PostAsync(Client(_app), "/account/register");
        var client = Client(_app);

        var failed = await PostAsync(client, "/account/register");

        Assert.Equal("/login?error=exists", failed.Headers.Location!.OriginalString);
        Assert.Contains("Такий email уже зареєстрований.",
            WebUtility.HtmlDecode(await Client(_app).GetStringAsync(failed.Headers.Location)));
        await AssertKeptAsync(client, failed, "/account/register", "/account/login");
        using var scope = _app.Services.CreateScope();
        Assert.Single(scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().Users.ToList());
    }

    [Fact]
    public async Task A_refused_address_has_its_own_message_and_is_kept()
    {
        const string email = "o'cook@example.com";
        var client = Client(_app);

        var failed = await PostAsync(client, "/account/register", email: email);

        Assert.Equal("/login?error=email", failed.Headers.Location!.OriginalString);
        var form = Form(WebUtility.HtmlDecode(await client.GetStringAsync(failed.Headers.Location)), "/account/register");
        Assert.Contains("Ця адреса email не підходить. Перевір її або спробуй іншу.", form);
        Assert.Contains($"value=\"{email}\"", form);
        Assert.DoesNotContain("Пароль має містити", form);
    }

    [Fact]
    public async Task The_rate_limit_keeps_the_email()
    {
        using var app = _app.WithWebHostBuilder(builder => builder.UseSetting("RateLimits:AuthPerMinute", "1"));
        var client = Client(app);
        await PostAsync(client, "/account/login", "wrong-password");

        var limited = await PostAsync(client, "/account/register");

        Assert.Equal("/login?error=limit-register", limited.Headers.Location!.OriginalString);
        await AssertKeptAsync(client, limited, "/account/register", "/account/login");
    }

    [Theory]
    [InlineData("/account/Login")]
    [InlineData("/account/login/")]
    public async Task The_rate_limit_names_the_form_however_the_path_is_written(string url)
    {
        using var app = _app.WithWebHostBuilder(builder => builder.UseSetting("RateLimits:AuthPerMinute", "1"));
        var client = Client(app);
        await PostAsync(client, "/account/register", "short");

        var limited = await PostAsync(client, url);

        Assert.Equal("/login?error=limit-login", limited.Headers.Location!.OriginalString);
        await AssertKeptAsync(client, limited, "/account/login", "/account/register");
    }

    [Fact]
    public async Task A_limited_post_without_a_token_keeps_nothing()
    {
        using var app = _app.WithWebHostBuilder(builder => builder.UseSetting("RateLimits:AuthPerMinute", "1"));
        var client = Client(app);
        await PostAsync(client, "/account/login", "wrong-password");

        var limited = await client.PostAsync("/account/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["email"] = "planted@example.com",
            ["returnUrl"] = "/silpo",
            ["add"] = "plov-pork"
        }));

        Assert.Equal("/login?error=limit", limited.Headers.Location!.OriginalString);
        Assert.Null(EmailCookie(limited));
    }

    [Fact]
    public async Task A_limited_malformed_post_is_redirected()
    {
        using var app = _app.WithWebHostBuilder(builder => builder.UseSetting("RateLimits:AuthPerMinute", "1"));
        var client = Client(app);
        await PostAsync(client, "/account/login", "wrong-password");
        var content = new StringContent("email=planted@example.com");
        content.Headers.ContentType = new("multipart/form-data"); // no boundary

        var limited = await client.PostAsync("/account/login", content);

        Assert.Equal(HttpStatusCode.Redirect, limited.StatusCode);
        Assert.Equal("/login?error=limit", limited.Headers.Location!.OriginalString);
        Assert.Null(EmailCookie(limited));
    }

    [Theory]
    [InlineData("/account/register")]
    [InlineData("/account/login")]
    public async Task Success_erases_the_email(string url)
    {
        if (url == "/account/login")
        {
            await PostAsync(Client(_app), "/account/register");
        }

        var response = await PostAsync(Client(_app), url);

        Assert.Contains("expires=Thu, 01 Jan 1970", EmailCookie(response));
    }

    [Theory]
    [InlineData("/login")]
    [InlineData("/login?error=login&returnUrl=%2F%3Frecipe%3Dplov-pork&add=plov-pork")]
    public async Task The_sign_in_form_links_to_the_help(string url)
    {
        var html = await Client(_app).GetStringAsync(url);

        Assert.Contains("href=\"/help#vhid\" target=\"_top\"", Form(html, "/account/login"));
        Assert.DoesNotContain("/help#vhid", Form(html, "/account/register"));
    }

    [Fact]
    public async Task Without_providers_only_the_email_forms_are_shown()
    {
        var html = await Client(_app).GetStringAsync("/login");

        Assert.DoesNotContain("/account/external", html);
        Assert.Contains("action=\"/account/login\"", html);
        Assert.Contains("action=\"/account/register\"", html);
    }
}
