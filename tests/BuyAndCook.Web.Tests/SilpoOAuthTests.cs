using System.Net;
using System.Net.Http.Json;
using System.Text;
using BuyAndCook.Application.Abstractions;
using BuyAndCook.Infrastructure.Persistence;
using BuyAndCook.Web.Silpo;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace BuyAndCook.Web.Tests;

public sealed class SilpoOAuthTests : IDisposable, IDatabasePathProvider
{
    private const string Issuer = "https://mcp.silpo.ua";
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"silpo-{Guid.NewGuid():N}.db");
    private readonly FakeServer _server = new();
    private readonly SilpoTokenStore _store;
    private readonly SilpoOAuth _oauth;

    public SilpoOAuthTests()
    {
        _store = new SilpoTokenStore(new SqliteConnectionFactory(this), new EphemeralDataProtectionProvider());
        _oauth = new SilpoOAuth(new HttpClient(_server), new SilpoMcpSettings(), _store);
    }

    public string GetDatabasePath() => _path;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private async Task<SilpoSignInAttempt> SignInAsync()
    {
        var (_, attempt) = await _oauth.StartAsync("http://localhost/silpo/callback", default);
        Assert.True(await _oauth.CompleteAsync("u", attempt, "code", attempt.State, Issuer, default));
        return attempt;
    }

    [Fact]
    public async Task Sign_in_uses_pkce_and_stores_tokens_encrypted()
    {
        var (url, attempt) = await _oauth.StartAsync("http://localhost/silpo/callback", default);
        var query = QueryHelpers.ParseQuery(new Uri(url).Query);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.DoesNotContain(attempt.Verifier, url);

        Assert.True(await _oauth.CompleteAsync("u", attempt, "code", attempt.State, Issuer, default));
        Assert.Equal(attempt.Verifier, _server.LastForm["code_verifier"]);
        Assert.Equal("access-1", await _oauth.GetAccessTokenAsync("u", null, default));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var file = Encoding.UTF8.GetString(File.ReadAllBytes(_path));
        Assert.DoesNotContain("access-1", file);
        Assert.DoesNotContain("refresh-1", file);
    }

    [Theory]
    [InlineData("wrong", Issuer)]
    [InlineData(null, "https://evil.example")]
    [InlineData(null, null)]
    public async Task A_foreign_callback_is_rejected(string? state, string? issuer)
    {
        var (_, attempt) = await _oauth.StartAsync("http://localhost/silpo/callback", default);
        Assert.False(await _oauth.CompleteAsync("u", attempt, "code", state ?? attempt.State, issuer, default));
        Assert.Null(_store.GetTokens("u"));
    }

    [Fact]
    public async Task The_app_registers_once_per_callback_address()
    {
        await SignInAsync();
        await SignInAsync();
        Assert.Equal(1, _server.Registrations);
    }

    [Fact]
    public async Task Parallel_calls_with_a_refused_token_refresh_it_once()
    {
        await SignInAsync();
        var tokens = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => _oauth.GetAccessTokenAsync("u", "access-1", default)));
        Assert.All(tokens, token => Assert.Equal("access-2", token));
        Assert.Equal("refresh-2", _store.GetTokens("u")!.RefreshToken);
    }

    [Fact]
    public async Task A_rejected_refresh_requires_a_new_sign_in()
    {
        await SignInAsync();
        _server.TokenStatus = HttpStatusCode.BadRequest;
        await Assert.ThrowsAsync<SilpoSignInRequiredException>(() => _oauth.GetAccessTokenAsync("u", "access-1", default));
        Assert.Null(_store.GetTokens("u"));
    }

    [Fact]
    public async Task An_outage_during_refresh_keeps_the_sign_in()
    {
        await SignInAsync();
        _server.TokenStatus = HttpStatusCode.ServiceUnavailable;
        await Assert.ThrowsAsync<HttpRequestException>(() => _oauth.GetAccessTokenAsync("u", "access-1", default));
        Assert.NotNull(_store.GetTokens("u"));
    }

    [Fact]
    public async Task Disconnect_revokes_and_forgets()
    {
        await SignInAsync();
        await _oauth.DisconnectAsync("u", default);
        Assert.Equal("refresh-1", _server.LastForm["token"]);
        Assert.Null(_store.GetTokens("u"));
    }

    private sealed class FakeServer : HttpMessageHandler
    {
        private int _issued;
        public int Registrations { get; private set; }
        public HttpStatusCode TokenStatus { get; set; } = HttpStatusCode.OK;
        public Dictionary<string, string> LastForm { get; private set; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/register")
            {
                Registrations++;
                return new HttpResponseMessage(HttpStatusCode.Created) { Content = JsonContent.Create(new { client_id = "client" }) };
            }

            LastForm = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken)).ToDictionary(item => item.Key, item => item.Value.ToString());
            if (TokenStatus != HttpStatusCode.OK)
            {
                return new HttpResponseMessage(TokenStatus);
            }

            _issued++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { access_token = $"access-{_issued}", refresh_token = $"refresh-{_issued}", expires_in = 3600 })
            };
        }
    }
}
