using System.Text.Json;
using BuyAndCook.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;

namespace BuyAndCook.Web.Silpo;

public sealed record SilpoTokens(string ClientId, string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt);

/// <summary>Encrypted at rest, one row per user. Only the server reads it.</summary>
public sealed class SilpoTokenStore
{
    private readonly SqliteConnectionFactory _connections;
    private readonly IDataProtector _protector;

    public SilpoTokenStore(SqliteConnectionFactory connections, IDataProtectionProvider protection)
    {
        _connections = connections;
        _protector = protection.CreateProtector("BuyAndCook.Silpo.Tokens.v1");
        Execute("CREATE TABLE IF NOT EXISTS silpo_secret (id TEXT PRIMARY KEY, payload TEXT NOT NULL)");
    }

    public SilpoTokens? GetTokens(string userId) =>
        Get("user:" + userId) is { } json ? JsonSerializer.Deserialize<SilpoTokens>(json) : null;

    public void SaveTokens(string userId, SilpoTokens tokens) => Save("user:" + userId, JsonSerializer.Serialize(tokens));

    public void DeleteTokens(string userId) =>
        Execute("DELETE FROM silpo_secret WHERE id = $id", ("$id", "user:" + userId));

    public string? GetClientId(string redirectUri) => Get("client:" + redirectUri);

    public void SaveClientId(string redirectUri, string clientId) => Save("client:" + redirectUri, clientId);

    private string? Get(string id)
    {
        using var connection = _connections.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload FROM silpo_secret WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        if (command.ExecuteScalar() is not string payload)
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(payload);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // Encryption keys were replaced: the row is useless, the user signs in again.
            return null;
        }
    }

    private void Save(string id, string value) => Execute(
        "INSERT INTO silpo_secret (id, payload) VALUES ($id, $payload) ON CONFLICT(id) DO UPDATE SET payload = $payload",
        ("$id", id),
        ("$payload", _protector.Protect(value)));

    private void Execute(string sql, params (string Name, string Value)[] parameters)
    {
        using var connection = _connections.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }
}
