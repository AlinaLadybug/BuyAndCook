using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using BuyAndCook.Application.Abstractions;
using BuyAndCook.Domain.Models;
using BuyAndCook.Infrastructure.Persistence;
using BuyAndCook.Web.Silpo;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace BuyAndCook.Web.Tests;

/// <summary>The real OAuth and MCP clients over HTTP against a local server, from sign-in to a filled cart.</summary>
public sealed class SilpoWireTests : IAsyncLifetime, IDatabasePathProvider
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"silpo-{Guid.NewGuid():N}.db");
    private readonly ConcurrentBag<string> _userAgents = new();
    private readonly StubSilpoMcp _store = new();
    private WebApplication _server = null!;
    private string _validToken = "";
    private int _issued;
    private int _refused;

    public string GetDatabasePath() => _path;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _server = builder.Build();
        _server.MapPost("/register", () => Results.Json(new { client_id = "client" }, statusCode: 201));
        _server.MapPost("/token", () =>
        {
            _validToken = $"token-{++_issued}";
            return Results.Json(new { access_token = _validToken, refresh_token = "refresh", expires_in = 3600 });
        });
        _server.MapPost("/mcp", async (HttpContext context) =>
        {
            _userAgents.Add(context.Request.Headers.UserAgent.ToString());
            if (context.Request.Headers.Authorization != "Bearer " + _validToken)
            {
                Interlocked.Increment(ref _refused);
                return Results.StatusCode(401);
            }

            var message = (await JsonNode.ParseAsync(context.Request.Body))!;
            if (message["id"] == null)
            {
                return Results.Accepted();
            }

            var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = message["id"]!.DeepClone() };
            switch (message["method"]!.GetValue<string>())
            {
                case "initialize":
                    reply["result"] = new JsonObject
                    {
                        ["protocolVersion"] = message["params"]!["protocolVersion"]!.DeepClone(),
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                        ["serverInfo"] = new JsonObject { ["name"] = "local", ["version"] = "1" }
                    };
                    break;
                case "tools/call":
                    var result = await _store.CallAsync("guest", message["params"]!["name"]!.GetValue<string>(), message["params"]!["arguments"]!);
                    reply["result"] = new JsonObject
                    {
                        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.GetRawText() })
                    };
                    break;
                default:
                    reply["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" };
                    break;
            }

            return Results.Text(reply.ToJsonString(), "application/json");
        });
        await _server.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    [Fact]
    public async Task Sign_in_search_and_fill_the_cart_even_when_the_token_expires_midway()
    {
        var url = _server.Urls.Single();
        var settings = new SilpoMcpSettings { ServerUrl = url };
        var oauth = new SilpoOAuth(new HttpClient(), settings, new SilpoTokenStore(new SqliteConnectionFactory(this), new EphemeralDataProtectionProvider()));
        var shop = new SilpoShop(new SilpoMcp(new HttpClient(), settings, oauth));

        var (_, attempt) = await oauth.StartAsync("http://localhost/silpo/callback", default);
        Assert.True(await oauth.CompleteAsync("u", attempt, "code", attempt.State, url, default));

        var address = (await shop.FindAddressAsync("u", "Київ, Тестова, 1")).Single();
        var option = (await shop.GetDeliveryOptionsAsync("u", address)).First();
        var slot = (await shop.GetSlotsAsync("u", option.BranchId!, option.Type)).First();
        var cart = await shop.SetDeliveryAsync("u", null, address, option.Type, null, option.BranchId!, slot);
        var beans = (await shop.FindProductsAsync("u", cart, IngredientNeeds.Build(new[] { new Ingredient("Квасоля", 500, "г") })))[0][0];

        _validToken = "revoked by the server";
        var result = await shop.AddAsync("u", cart, new[] { new CartAddition(beans.Product, beans.Quantity, false) });

        Assert.Empty(result.Failed);
        Assert.Equal(2, Assert.Single(result.Cart.Lines).Quantity);
        Assert.Equal(1, _refused);
        Assert.Equal(2, _issued);
        Assert.All(_userAgents, agent => Assert.Equal(settings.UserAgent, agent));
    }
}
