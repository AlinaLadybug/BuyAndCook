using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace BuyAndCook.Web.Silpo;

public sealed class SilpoMcpSettings
{
    public string ServerUrl { get; set; } = "https://mcp.silpo.ua";
    public string UserAgent { get; set; } = "BuyAndCook/0.1";

    /// <summary>Public address of this app, used for the sign-in callback. Empty: taken from the request (local runs).</summary>
    public string PublicUrl { get; set; } = string.Empty;

    /// <summary>In-memory fake store for tests. Honoured in Development only.</summary>
    public bool UseStub { get; set; }
}

/// <summary>The user has no valid Silpo sign-in and must connect again.</summary>
public sealed class SilpoSignInRequiredException : Exception
{
}

public sealed record SilpoSignInAttempt(string State, string Verifier, string ClientId, string RedirectUri);

/// <summary>OAuth 2.1 authorization code flow with PKCE against the official Silpo MCP server.</summary>
public sealed class SilpoOAuth(HttpClient http, SilpoMcpSettings settings, SilpoTokenStore store)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _refreshLocks = new();
    private readonly SemaphoreSlim _registrationLock = new(1, 1);

    private string Server => settings.ServerUrl.TrimEnd('/');
    private string Resource => Server + "/mcp";

    public async Task<(string Url, SilpoSignInAttempt Attempt)> StartAsync(string redirectUri, CancellationToken cancellationToken)
    {
        var clientId = await GetClientIdAsync(redirectUri, cancellationToken);
        var attempt = new SilpoSignInAttempt(RandomToken(), RandomToken(), clientId, redirectUri);
        var url = QueryHelpers.AddQueryString(Server + "/authorize", new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["state"] = attempt.State,
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(attempt.Verifier))),
            ["code_challenge_method"] = "S256",
            ["resource"] = Resource
        });
        return (url, attempt);
    }

    /// <summary>Validates the callback and stores the tokens. False when the callback does not belong to this attempt.</summary>
    public async Task<bool> CompleteAsync(string userId, SilpoSignInAttempt attempt, string? code, string? state, string? issuer, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state)
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(attempt.State))
            || issuer?.TrimEnd('/') != Server)
        {
            return false;
        }

        var tokens = await RequestTokensAsync(attempt.ClientId, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = attempt.RedirectUri,
            ["code_verifier"] = attempt.Verifier
        }, null, cancellationToken);
        if (tokens == null)
        {
            return false;
        }

        store.SaveTokens(userId, tokens);
        return true;
    }

    /// <summary>A usable access token. Pass the token the server just refused to force a refresh.</summary>
    public async Task<string> GetAccessTokenAsync(string userId, string? refusedToken, CancellationToken cancellationToken)
    {
        var gate = _refreshLocks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var tokens = store.GetTokens(userId) ?? throw new SilpoSignInRequiredException();
            if (tokens.AccessToken != refusedToken && tokens.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
            {
                return tokens.AccessToken;
            }

            var refreshed = tokens.RefreshToken == null
                ? null
                : await RequestTokensAsync(tokens.ClientId, new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = tokens.RefreshToken
                }, tokens.RefreshToken, cancellationToken);
            if (refreshed == null)
            {
                store.DeleteTokens(userId);
                throw new SilpoSignInRequiredException();
            }

            store.SaveTokens(userId, refreshed);
            return refreshed.AccessToken;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task DisconnectAsync(string userId, CancellationToken cancellationToken)
    {
        // Under the refresh lock, so a refresh in flight cannot save the tokens again afterwards.
        var gate = _refreshLocks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
        // Not cancellable: closing the page must not leave the tokens stored.
        await gate.WaitAsync(CancellationToken.None);
        SilpoTokens? tokens;
        try
        {
            tokens = store.GetTokens(userId);
            store.DeleteTokens(userId);
        }
        finally
        {
            gate.Release();
        }
        if (tokens == null)
        {
            return;
        }

        try
        {
            using var response = await PostFormAsync("/token", new Dictionary<string, string>
            {
                ["client_id"] = tokens.ClientId,
                ["token"] = tokens.RefreshToken ?? tokens.AccessToken
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // The local copy is gone already; an unreachable server must not block signing out.
        }
    }

    private async Task<string> GetClientIdAsync(string redirectUri, CancellationToken cancellationToken)
    {
        await _registrationLock.WaitAsync(cancellationToken);
        try
        {
            if (store.GetClientId(redirectUri) is { } known)
            {
                return known;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, Server + "/register")
            {
                Content = JsonContent.Create(new
                {
                    client_name = "BuyAndCook",
                    redirect_uris = new[] { redirectUri },
                    grant_types = new[] { "authorization_code", "refresh_token" },
                    response_types = new[] { "code" },
                    token_endpoint_auth_method = "none"
                })
            };
            request.Headers.UserAgent.ParseAdd(settings.UserAgent);
            using var response = await http.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
            var clientId = body.GetProperty("client_id").GetString()!;
            store.SaveClientId(redirectUri, clientId);
            return clientId;
        }
        finally
        {
            _registrationLock.Release();
        }
    }

    /// <summary>Null when the server rejects the grant; throws when the server is unavailable.</summary>
    private async Task<SilpoTokens?> RequestTokensAsync(string clientId, Dictionary<string, string> form, string? currentRefreshToken, CancellationToken cancellationToken)
    {
        form["client_id"] = clientId;
        form["resource"] = Resource;
        using var response = await PostFormAsync("/token", form, cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        var lifetime = body.TryGetProperty("expires_in", out var seconds) ? seconds.GetDouble() : 3600;
        return new SilpoTokens(
            clientId,
            body.GetProperty("access_token").GetString()!,
            body.TryGetProperty("refresh_token", out var refresh) && refresh.GetString() is { Length: > 0 } next ? next : currentRefreshToken,
            DateTimeOffset.UtcNow.AddSeconds(lifetime));
    }

    private async Task<HttpResponseMessage> PostFormAsync(string path, Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Server + path) { Content = new FormUrlEncodedContent(form) };
        request.Headers.UserAgent.ParseAdd(settings.UserAgent);
        return await http.SendAsync(request, cancellationToken);
    }

    private static string RandomToken() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
}
