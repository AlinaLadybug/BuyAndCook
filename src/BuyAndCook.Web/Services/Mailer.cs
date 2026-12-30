using System.Collections.Concurrent;
using System.Net.Http.Json;

namespace BuyAndCook.Web.Services;

public sealed record Letter(string To, string Subject, string Text, string Html);

/// <summary>
/// The app's own letter sender. Deliberately not Identity's IEmailSender: registering that one would make
/// /api/auth/register send confirmation letters.
/// </summary>
public interface IMailer
{
    Task SendAsync(Letter letter, CancellationToken cancellationToken);
}

/// <summary>Brevo's HTTP API (SMTP is blocked on Render's free plan).</summary>
public sealed class BrevoMailer(HttpClient http, string apiKey, string from) : IMailer
{
    public async Task SendAsync(Letter letter, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.brevo.com/v3/smtp/email")
        {
            Content = JsonContent.Create(new
            {
                sender = new { name = "BuyAndCook", email = from },
                to = new[] { new { email = letter.To } },
                subject = letter.Subject,
                textContent = letter.Text,
                htmlContent = letter.Html
            })
        };
        request.Headers.Add("api-key", apiKey);
        using var response = await http.SendAsync(request, cancellationToken);
        // The body of an error may repeat the address, so only the status travels on.
        response.EnsureSuccessStatusCode();
    }
}

/// <summary>Keeps letters in memory. Development only, for the tests: see /dev/letters.</summary>
public sealed class StubMailer : IMailer
{
    public ConcurrentQueue<Letter> Letters { get; } = new();

    public Task SendAsync(Letter letter, CancellationToken cancellationToken)
    {
        Letters.Enqueue(letter);
        return Task.CompletedTask;
    }
}
