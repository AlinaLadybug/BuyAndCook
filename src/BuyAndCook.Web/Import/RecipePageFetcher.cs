using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

[assembly: InternalsVisibleTo("BuyAndCook.Web.Tests")]

namespace BuyAndCook.Web.Import;

public enum RecipeFetchError
{
    BadAddress,
    NotAllowed,
    Robots,
    NotFound,
    NotHtml,
    TooLarge,
    Timeout,
    Failed,
    Limit
}

/// <summary>Either the page with its final address, or one reason why there is none.</summary>
public sealed record RecipeFetchResult(string? Html, Uri? Address, RecipeFetchError? Error);

/// <summary>
/// Fetches a page at an address chosen by a user, so everything here guards against SSRF.
/// The limits live in the instance: register it as a singleton.
/// </summary>
public sealed partial class RecipePageFetcher : IRecipePageSource, IDisposable
{
    private const string UserAgent = "BuyAndCook/1.0 (recipe import requested by a user)";
    private const int MaxAddressLength = 2048;
    private const int MaxPageBytes = 2 * 1024 * 1024;
    private const int MaxRobotsBytes = 512 * 1024;
    private const int MaxRedirects = 3;
    private static readonly TimeSpan TotalTime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RobotsTime = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time;
    private readonly ILogger<RecipePageFetcher> _logger;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;
    private readonly Func<IPEndPoint, CancellationToken, ValueTask<Stream>> _connect;
    private readonly FetchLimits _limits;
    private readonly HttpMessageInvoker _http;

    public RecipePageFetcher(TimeProvider time, ILogger<RecipePageFetcher> logger)
        : this(time, logger, Dns.GetHostAddressesAsync, ConnectSocketAsync, null)
    {
    }

    /// <summary>For tests: names, sockets, one extra root and the connect timer. The checks cannot be replaced.</summary>
    internal RecipePageFetcher(
        TimeProvider time,
        ILogger<RecipePageFetcher> logger,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        Func<IPEndPoint, CancellationToken, ValueTask<Stream>> connect,
        X509Certificate2? testRoot,
        TimeSpan? connectTimeout = null)
    {
        _time = time;
        _logger = logger;
        _resolve = resolve;
        _connect = connect;
        _limits = new FetchLimits(time);
        _http = new HttpMessageInvoker(new SocketsHttpHandler
        {
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            Credentials = null,
            // No trace identifiers of our own requests in what a stranger's server receives.
            ActivityHeadersPropagator = null,
            AutomaticDecompression = DecompressionMethods.All,
            // Bounds a connection attempt that outlives its request. A real timer: the handler takes no TimeProvider.
            ConnectTimeout = connectTimeout ?? TotalTime,
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            // A response we drop is closed at once: draining would read on after the slot and the deadline.
            MaxResponseDrainSize = 0,
            ResponseDrainTimeout = TimeSpan.Zero,
            SslOptions = new SslClientAuthenticationOptions { CertificateChainPolicy = ChainPolicy(testRoot) },
            ConnectCallback = (context, cancellationToken) => ConnectCheckedAsync(context.DnsEndPoint, cancellationToken)
        });
    }

    public void Dispose() => _http.Dispose();

    // By default .NET downloads a missing issuer from an address written in the server's certificate, and
    // revocation lists too, through its own client and past ConnectCheckedAsync.
    private static X509ChainPolicy ChainPolicy(X509Certificate2? testRoot)
    {
        var policy = new X509ChainPolicy
        {
            DisableCertificateDownloads = true,
            RevocationMode = X509RevocationMode.NoCheck,
            VerificationTimeIgnored = true
        };
        if (testRoot is not null)
        {
            policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            policy.CustomTrustStore.Add(testRoot);
        }

        return policy;
    }

    public async Task<RecipeFetchResult> FetchAsync(string userId, string address, CancellationToken cancellationToken)
    {
        if (!TryNormalize(address, out var page))
        {
            return Refuse(null, RecipeFetchError.BadAddress);
        }

        using var slot = _limits.TryEnter(userId);
        if (slot is null)
        {
            return Refuse(page, RecipeFetchError.Limit);
        }

        using var deadline = new CancellationTokenSource(TotalTime, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            for (var redirects = 0; ; redirects++)
            {
                if (await CheckRobotsAsync(page, linked.Token) is { } refusal)
                {
                    return Refuse(page, refusal);
                }

                using var response = await SendAsync(page, "text/html,application/xhtml+xml", linked.Token);
                if (IsRedirect(response.StatusCode))
                {
                    if (redirects == MaxRedirects || response.Headers.Location is not { } location)
                    {
                        return Refuse(page, RecipeFetchError.Failed);
                    }

                    if (!TryFollow(page, location, out var next))
                    {
                        return Refuse(page, RecipeFetchError.NotAllowed);
                    }

                    page = next;
                    continue;
                }

                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                {
                    return Refuse(page, RecipeFetchError.NotFound);
                }

                // An encoding left on the content is one the handler could not undo.
                if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentEncoding.Count > 0)
                {
                    return Refuse(page, RecipeFetchError.Failed);
                }

                var type = ContentType(response.Content);
                if (!string.Equals(type?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(type?.MediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
                {
                    return Refuse(page, RecipeFetchError.NotHtml);
                }

                if (response.Content.Headers.ContentLength > MaxPageBytes)
                {
                    return Refuse(page, RecipeFetchError.TooLarge);
                }

                var (body, truncated) = await ReadAsync(response.Content, MaxPageBytes, linked.Token);
                return truncated
                    ? Refuse(page, RecipeFetchError.TooLarge)
                    : new RecipeFetchResult(Decode(body, type!.CharSet), page, null);
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            return Refuse(page, IsNotPublic(exception) ? RecipeFetchError.NotAllowed
                : deadline.IsCancellationRequested ? RecipeFetchError.Timeout
                : RecipeFetchError.Failed);
        }
    }

    // .NET refuses a trailing ";", which real servers send.
    private static MediaTypeHeaderValue? ContentType(HttpContent content) =>
        content.Headers.ContentType
        ?? (content.Headers.NonValidated.TryGetValues("Content-Type", out var raw)
            && MediaTypeHeaderValue.TryParse(raw.ToString().TrimEnd(';', ' ', '\t'), out var parsed)
                ? parsed
                : null);

    private async Task<RecipeFetchError?> CheckRobotsAsync(Uri page, CancellationToken cancellationToken)
    {
        using var own = new CancellationTokenSource(RobotsTime, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, own.Token);
        try
        {
            var robots = new Uri(page, "/robots.txt");
            for (var redirects = 0; ; redirects++)
            {
                using var response = await SendAsync(robots, "text/plain", linked.Token);
                if (IsRedirect(response.StatusCode))
                {
                    if (redirects == MaxRedirects || response.Headers.Location is not { } location)
                    {
                        return RecipeFetchError.Robots;
                    }

                    if (!TryFollow(robots, location, out var next))
                    {
                        return RecipeFetchError.NotAllowed;
                    }

                    robots = next;
                    continue;
                }

                if ((int)response.StatusCode is >= 400 and < 500)
                {
                    return null;
                }

                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentEncoding.Count > 0)
                {
                    return RecipeFetchError.Robots;
                }

                // A longer file is read up to the limit, as RFC 9309 allows.
                // The line the limit cut is left out: half a "Disallow" forbids more than the whole one.
                var (body, truncated) = await ReadAsync(response.Content, MaxRobotsBytes, linked.Token);
                var length = truncated ? body.AsSpan().LastIndexOfAny((byte)'\n', (byte)'\r') + 1 : body.Length;
                return RobotsRules.Allows(Encoding.UTF8.GetString(body, 0, length), page.PathAndQuery)
                    ? null
                    : RecipeFetchError.Robots;
            }
        }
        catch (Exception exception) when (own.IsCancellationRequested && !cancellationToken.IsCancellationRequested && !IsNotPublic(exception))
        {
            return RecipeFetchError.Robots;
        }
    }

    private Task<HttpResponseMessage> SendAsync(Uri address, string accept, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", accept);
        return _http.SendAsync(request, cancellationToken);
    }

    // The only way out: resolve here, check every answer, connect to a checked address and nothing else.
    private async ValueTask<Stream> ConnectCheckedAsync(DnsEndPoint target, CancellationToken cancellationToken)
    {
        var addresses = await _resolve(target.Host, cancellationToken).WaitAsync(cancellationToken);
        if (!addresses.All(PublicAddress.Contains))
        {
            throw new NotPublicAddressException();
        }

        Exception failure = new SocketException((int)SocketError.HostNotFound);
        foreach (var address in addresses)
        {
            try
            {
                return await _connect(new IPEndPoint(address, target.Port), cancellationToken);
            }
            catch (Exception exception) when (exception is SocketException or IOException)
            {
                failure = exception;
            }
        }

        throw failure;
    }

    private static async ValueTask<Stream> ConnectSocketAsync(IPEndPoint endPoint, CancellationToken cancellationToken)
    {
        var socket = new Socket(endPoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(endPoint, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>HTTPS on 443, a host name in its ASCII form, no credentials. The fragment is dropped.</summary>
    internal static bool TryNormalize(string? address, out Uri normalized)
    {
        normalized = null!;
        if (address is null || address.Length > MaxAddressLength)
        {
            return false;
        }

        // Uri and IdnMapping throw for some odd hosts, at construction or later at a property.
        try
        {
            if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps || uri.Port != 443 || uri.UserInfo.Length > 0
                || uri.HostNameType != UriHostNameType.Dns)
            {
                return false;
            }

            var host = new IdnMapping().GetAscii(uri.IdnHost.TrimEnd('.')).ToLowerInvariant();

            // Checked again after the mapping: full-width digits and dots turn into an IP literal.
            if (!HostName().IsMatch(host) || IPAddress.TryParse(host, out _)
                || !Uri.TryCreate("https://" + host + uri.PathAndQuery, UriKind.Absolute, out var result)
                || result.HostNameType != UriHostNameType.Dns || result.AbsoluteUri.Length > MaxAddressLength)
            {
                return false;
            }

            normalized = result;
            return true;
        }
        catch (Exception exception) when (exception is UriFormatException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryFollow(Uri from, Uri location, out Uri next)
    {
        next = null!;
        return Uri.TryCreate(from, location, out var target) && TryNormalize(target.AbsoluteUri, out next);
    }

    private static bool IsRedirect(HttpStatusCode status) => (int)status is 301 or 302 or 303 or 307 or 308;

    private static bool IsNotPublic(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            if (exception is NotPublicAddressException)
            {
                return true;
            }
        }

        return false;
    }

    // Counts what comes out of the decompression, so a small compressed bomb stops at the same limit.
    private static async Task<(byte[] Body, bool Truncated)> ReadAsync(HttpContent content, int limit, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var body = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            var room = limit - (int)body.Length;
            body.Write(buffer, 0, Math.Min(read, room));
            if (read > room)
            {
                return (body.ToArray(), true);
            }
        }

        return (body.ToArray(), false);
    }

    // Byte order mark, then the header, then <meta>, then UTF-8. Bad bytes become replacement characters.
    private static string Decode(byte[] body, string? headerCharset)
    {
        var encoding = Find(headerCharset);
        if (encoding is null)
        {
            var head = Encoding.Latin1.GetString(body, 0, Math.Min(body.Length, 4096));
            encoding = Find(MetaCharset().Match(head).Groups[1].Value) ?? Encoding.UTF8;
        }

        using var reader = new StreamReader(new MemoryStream(body), encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static Encoding? Find(string? charset)
    {
        var name = charset?.Trim(' ', '"', '\'').ToLowerInvariant();
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        // A label browsers accept and .NET does not.
        if (name is "cp1251" or "x-cp1251")
        {
            name = "windows-1251";
        }

        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    // Only the host and the reason: the path and the query may say something about the user.
    private RecipeFetchResult Refuse(Uri? address, RecipeFetchError error)
    {
        _logger.LogInformation("Recipe page not fetched from {Host}: {Reason}", address?.Host ?? "(invalid)", error);
        return new RecipeFetchResult(null, null, error);
    }

    [GeneratedRegex(@"^(?=.{1,253}\z)[a-z0-9_-]{1,63}(\.[a-z0-9_-]{1,63})*\z")]
    private static partial Regex HostName();

    [GeneratedRegex(@"<meta\s[^>]*?charset\s*=\s*[""']?\s*([A-Za-z0-9_:.-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex MetaCharset();

    private sealed class NotPublicAddressException : Exception;
}
