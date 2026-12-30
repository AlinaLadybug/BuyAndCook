using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Hosting;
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
            GoogleDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = new FakeGoogle()));
    });

    public void Dispose()
    {
        _app.Dispose();
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private sealed class FakeGoogle : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var json = request.Method == HttpMethod.Post
                ? """{"access_token":"token","token_type":"Bearer","expires_in":3600}"""
                : """{"id":"42","email":"cook@example.com","name":"Cook"}""";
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
        Assert.Equal("/login?error=exists&returnUrl=%2Fsilpo", await SignInWithGoogleAsync(Client()));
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
