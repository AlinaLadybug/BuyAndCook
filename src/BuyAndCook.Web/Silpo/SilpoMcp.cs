using System.Net;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace BuyAndCook.Web.Silpo;

/// <summary>Silpo refused or could not run a tool. The message is safe to show.</summary>
public sealed class SilpoToolException(string message) : Exception(message);

public interface ISilpoMcp
{
    Task<JsonElement> CallAsync(string userId, string tool, object arguments, CancellationToken cancellationToken = default);
}

public sealed class SilpoMcp(HttpClient http, SilpoMcpSettings settings, SilpoOAuth oauth) : ISilpoMcp
{
    public async Task<JsonElement> CallAsync(string userId, string tool, object arguments, CancellationToken cancellationToken = default)
    {
        var token = await oauth.GetAccessTokenAsync(userId, null, cancellationToken);
        try
        {
            return await ExecuteAsync(token, tool, arguments, cancellationToken);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            // 401 means the call was not executed, so repeating it is safe even for cart writes.
            token = await oauth.GetAccessTokenAsync(userId, token, cancellationToken);
            return await ExecuteAsync(token, tool, arguments, cancellationToken);
        }
    }

    private async Task<JsonElement> ExecuteAsync(string token, string tool, object arguments, CancellationToken cancellationToken)
    {
        // No logger is passed on purpose: tool responses are guest data and must not reach the logs.
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(settings.ServerUrl.TrimEnd('/') + "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string>
            {
                ["Authorization"] = "Bearer " + token,
                ["User-Agent"] = settings.UserAgent
            }
        }, http, null, false);

        await using var client = await McpClient.CreateAsync(transport, null, null, cancellationToken);
        var json = JsonSerializer.SerializeToElement(arguments, JsonSerializerOptions.Web);
        var parameters = json.EnumerateObject().ToDictionary(item => item.Name, item => (object?)item.Value);
        CallToolResult result;
        try
        {
            result = await client.CallToolAsync(tool, parameters, cancellationToken: cancellationToken);
        }
        catch (McpException)
        {
            throw new SilpoToolException($"Сільпо відхилило запит ({tool}).");
        }

        var payload = Payload(result);
        if (result.IsError == true
            || (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False))
        {
            throw new SilpoToolException($"Сільпо не виконало запит ({tool}).");
        }

        return payload;
    }

    private static JsonElement Payload(CallToolResult result)
    {
        if (result.StructuredContent is { } structured)
        {
            return JsonSerializer.SerializeToElement(structured);
        }

        var text = result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text;
        try
        {
            return string.IsNullOrWhiteSpace(text) ? default : JsonSerializer.Deserialize<JsonElement>(text);
        }
        catch (JsonException)
        {
            return default;
        }
    }
}
