using System.Text.Json;
using BuyAndCook.Web.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace BuyAndCook.Web.Silpo;

public sealed record SilpoTokens(string ClientId, string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt);

/// <summary>Encrypted at rest, one row per user. Only the server reads it.</summary>
public sealed class SilpoTokenStore
{
    private readonly IDbContextFactory<AppDbContext> _contexts;
    private readonly IDataProtector _protector;

    public SilpoTokenStore(IDbContextFactory<AppDbContext> contexts, IDataProtectionProvider protection)
    {
        _contexts = contexts;
        _protector = protection.CreateProtector("BuyAndCook.Silpo.Tokens.v1");
    }

    public SilpoTokens? GetTokens(string userId) =>
        Get("user:" + userId) is { } json ? JsonSerializer.Deserialize<SilpoTokens>(json) : null;

    public void SaveTokens(string userId, SilpoTokens tokens) => Save("user:" + userId, JsonSerializer.Serialize(tokens));

    public void DeleteTokens(string userId) => Delete("user:" + userId);

    // The stub has its own marker so that it never touches real tokens.
    public bool IsStubConnected(string userId) => Get("stub:" + userId) != null;

    public void SetStubConnected(string userId, bool connected)
    {
        if (connected)
        {
            Save("stub:" + userId, "");
        }
        else
        {
            Delete("stub:" + userId);
        }
    }

    public string? GetClientId(string redirectUri) => Get("client:" + redirectUri);

    public void SaveClientId(string redirectUri, string clientId) => Save("client:" + redirectUri, clientId);

    private string? Get(string id)
    {
        using var db = _contexts.CreateDbContext();
        if (db.SilpoSecrets.Find(id) is not { } secret)
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(secret.Payload);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // Encryption keys were replaced: the row is useless, the user signs in again.
            return null;
        }
    }

    private void Save(string id, string value)
    {
        using var db = _contexts.CreateDbContext();
        var payload = _protector.Protect(value);
        if (db.SilpoSecrets.Find(id) is { } secret)
        {
            secret.Payload = payload;
        }
        else
        {
            db.SilpoSecrets.Add(new SilpoSecret { Id = id, Payload = payload });
        }

        db.SaveChanges();
    }

    private void Delete(string id)
    {
        using var db = _contexts.CreateDbContext();
        db.SilpoSecrets.Where(secret => secret.Id == id).ExecuteDelete();
    }
}
