using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using BuyAndCook.Web.Import;
using Microsoft.Extensions.Logging;

namespace BuyAndCook.Web.Tests;

/// <summary>Everything runs against a TLS server on loopback; names and sockets are redirected to it.</summary>
public sealed class RecipePageFetcherTests : IDisposable
{
    private const string Site = "recipes.test";
    private static readonly IPAddress Public = IPAddress.Parse("93.184.216.34");

    private readonly TlsServer _server = new();
    private readonly Clock _clock = new();
    private readonly Recorder _log = new();
    private readonly ConcurrentQueue<string> _resolved = new();
    private readonly ConcurrentQueue<IPEndPoint> _connected = new();
    private readonly ConcurrentQueue<NetworkStream> _sockets = new();
    private Func<string, IPAddress[]> _dns = _ => [Public];
    private readonly List<RecipePageFetcher> _fetchers = [];

    public void Dispose()
    {
        _fetchers.ForEach(fetcher => fetcher.Dispose());
        _server.Dispose();
    }

    private RecipePageFetcher Create()
    {
        var fetcher = new RecipePageFetcher(
            _clock,
            _log,
            (host, _) =>
            {
                _resolved.Enqueue(host);
                return Task.FromResult(_dns(host));
            },
            async (endPoint, cancellationToken) =>
            {
                _connected.Enqueue(endPoint);
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                await socket.ConnectAsync(IPAddress.Loopback, _server.Port, cancellationToken);
                var stream = new NetworkStream(socket, ownsSocket: true);
                _sockets.Enqueue(stream);
                return stream;
            },
            _server.Root,
            // The one real timer left would fail handshakes on a starved machine.
            Timeout.InfiniteTimeSpan);
        _fetchers.Add(fetcher);
        return fetcher;
    }

    private Task<RecipeFetchResult> FetchAsync(string address = "https://recipes.test/borshch") =>
        Create().FetchAsync("user", address, default);

    // Address ranges

    [Theory]
    [InlineData("0.0.0.0", false)]
    [InlineData("0.255.255.255", false)]
    [InlineData("1.0.0.0", true)]
    [InlineData("9.255.255.255", true)]
    [InlineData("10.0.0.0", false)]
    [InlineData("10.255.255.255", false)]
    [InlineData("11.0.0.0", true)]
    [InlineData("100.63.255.255", true)]
    [InlineData("100.64.0.0", false)]
    [InlineData("100.127.255.255", false)]
    [InlineData("100.128.0.0", true)]
    [InlineData("126.255.255.255", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("127.255.255.255", false)]
    [InlineData("128.0.0.0", true)]
    [InlineData("169.253.255.255", true)]
    [InlineData("169.254.0.0", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("169.254.255.255", false)]
    [InlineData("169.255.0.0", true)]
    [InlineData("172.15.255.255", true)]
    [InlineData("172.16.0.0", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("172.32.0.0", true)]
    [InlineData("191.255.255.255", true)]
    [InlineData("192.0.0.0", false)]
    [InlineData("192.0.0.255", false)]
    [InlineData("192.0.1.0", true)]
    [InlineData("192.0.2.0", false)]
    [InlineData("192.0.2.255", false)]
    [InlineData("192.0.3.0", true)]
    [InlineData("192.88.99.1", false)]
    [InlineData("192.167.255.255", true)]
    [InlineData("192.168.0.0", false)]
    [InlineData("192.168.255.255", false)]
    [InlineData("192.169.0.0", true)]
    [InlineData("198.17.255.255", true)]
    [InlineData("198.18.0.0", false)]
    [InlineData("198.19.255.255", false)]
    [InlineData("198.20.0.0", true)]
    [InlineData("198.51.99.255", true)]
    [InlineData("198.51.100.0", false)]
    [InlineData("198.51.100.255", false)]
    [InlineData("198.51.101.0", true)]
    [InlineData("203.0.112.255", true)]
    [InlineData("203.0.113.0", false)]
    [InlineData("203.0.113.255", false)]
    [InlineData("203.0.114.0", true)]
    [InlineData("223.255.255.255", true)]
    [InlineData("224.0.0.0", false)]
    [InlineData("239.255.255.255", false)]
    [InlineData("240.0.0.0", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("::", false)]
    [InlineData("::1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("::ffff:169.254.169.254", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("::ffff:8.8.8.8", true)]
    [InlineData("::127.0.0.1", false)]
    [InlineData("::8.8.8.8", false)]
    [InlineData("64:ff9b::7f00:1", false)]
    [InlineData("64:ff9b:1::1", false)]
    [InlineData("100::1", false)]
    [InlineData("1fff:ffff:ffff:ffff:ffff:ffff:ffff:ffff", false)]
    [InlineData("2000::1", true)]
    [InlineData("2001::1", false)]
    [InlineData("2001:2::1", false)]
    [InlineData("2001:1ff:ffff:ffff:ffff:ffff:ffff:ffff", false)]
    [InlineData("2001:200::1", true)]
    [InlineData("2001:db7:ffff:ffff:ffff:ffff:ffff:ffff", true)]
    [InlineData("2001:db8::1", false)]
    [InlineData("2001:db9::1", true)]
    [InlineData("2002::1", false)]
    [InlineData("2002:7f00:1::1", false)]
    [InlineData("2003::1", true)]
    [InlineData("2a00:1450::1", true)]
    [InlineData("3ffe:ffff:ffff:ffff:ffff:ffff:ffff:ffff", true)]
    [InlineData("3fff::1", false)]
    [InlineData("3fff:1000::1", true)]
    [InlineData("4000::1", false)]
    [InlineData("5f00::1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("fdff::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fec0::1", false)]
    [InlineData("ff02::1", false)]
    public void Only_public_addresses_pass(string address, bool expected) =>
        Assert.Equal(expected, PublicAddress.Contains(IPAddress.Parse(address)));

    // The address typed by the user

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("recipes.test/a")]
    [InlineData("http://recipes.test/a")]
    [InlineData("ftp://recipes.test/a")]
    [InlineData("file:///etc/passwd")]
    [InlineData("https://recipes.test:8443/a")]
    [InlineData("https://recipes.test:80/a")]
    [InlineData("https://user@recipes.test/a")]
    [InlineData("https://user:secret@recipes.test/a")]
    [InlineData("https://127.0.0.1/")]
    [InlineData("https://127.1/")]
    [InlineData("https://2130706433/")]
    [InlineData("https://0x7f000001/")]
    [InlineData("https://0177.0.0.1/")]
    [InlineData("https://93.184.216.34/")]
    [InlineData("https://127.0.0.1./")]
    [InlineData("https://[::1]/")]
    [InlineData("https://[2a00:1450::1]/")]
    [InlineData("https://\uFF11\uFF12\uFF17\u3002\uFF10\u3002\uFF10\u3002\uFF11/")]
    [InlineData("https://a..b/")]
    public async Task A_bad_address_is_refused_before_anything_is_resolved(string? address)
    {
        var result = await Create().FetchAsync("user", address!, default);
        Assert.Equal(RecipeFetchError.BadAddress, result.Error);
        Assert.Empty(_resolved);
    }

    [Fact]
    public async Task An_overlong_address_is_refused() =>
        Assert.Equal(RecipeFetchError.BadAddress, (await FetchAsync("https://recipes.test/" + new string('a', 2048))).Error);

    [Fact]
    public void A_name_is_normalised()
    {
        Assert.True(RecipePageFetcher.TryNormalize("  HTTPS://Пример.TEST.:443/борщ?x=1#frag ", out var address));
        Assert.Equal("https://xn--e1afmkfd.test/%D0%B1%D0%BE%D1%80%D1%89?x=1", address.AbsoluteUri);
    }

    // Names and connections

    [Fact]
    public async Task A_page_is_fetched_from_the_checked_address()
    {
        var result = await FetchAsync("https://recipes.test/borshch#top");
        Assert.Null(result.Error);
        Assert.Equal("<p>Борщ</p>", result.Html);
        Assert.Equal("https://recipes.test/borshch", result.Address!.AbsoluteUri);
        Assert.All(_connected, endPoint => Assert.Equal(new IPEndPoint(Public, 443), endPoint));
        Assert.All(_resolved, host => Assert.Equal(Site, host));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("169.254.169.254")]
    [InlineData("::1")]
    [InlineData("fd00::1")]
    public async Task One_private_answer_among_public_ones_refuses_the_host(string address)
    {
        foreach (var answer in new[] { new[] { Public, IPAddress.Parse(address) }, new[] { IPAddress.Parse(address), Public } })
        {
            _dns = _ => answer;
            Assert.Equal(RecipeFetchError.NotAllowed, (await FetchAsync()).Error);
        }

        Assert.Empty(_connected);
    }

    [Fact]
    public async Task A_name_that_turns_private_is_refused()
    {
        var calls = 0;
        _dns = _ => Interlocked.Increment(ref calls) == 1 ? [Public] : [IPAddress.Loopback];
        var result = await FetchAsync();
        Assert.Equal(RecipeFetchError.NotAllowed, result.Error);
        Assert.Equal(new IPEndPoint(Public, 443), Assert.Single(_connected));
        Assert.Equal("/robots.txt", Assert.Single(_server.Requests).Path);
    }

    [Fact]
    public async Task The_next_checked_address_is_tried_when_one_does_not_answer()
    {
        var second = IPAddress.Parse("93.184.216.35");
        _dns = _ => [Public, second];
        var attempts = new ConcurrentQueue<IPAddress>();
        using var fetcher = new RecipePageFetcher(_clock, _log, (_, _) => Task.FromResult(_dns(Site)), (endPoint, _) =>
        {
            attempts.Enqueue(endPoint.Address);
            throw new SocketException((int)SocketError.NetworkUnreachable);
        }, _server.Root);
        Assert.Equal(RecipeFetchError.Failed, (await fetcher.FetchAsync("user", "https://recipes.test/", default)).Error);
        Assert.Equal([Public, second], attempts);
    }

    [Fact]
    public async Task A_name_without_addresses_fails()
    {
        _dns = _ => [];
        Assert.Equal(RecipeFetchError.Failed, (await FetchAsync()).Error);
    }

    [Fact]
    public async Task The_production_fetcher_refuses_localhost()
    {
        using var fetcher = new RecipePageFetcher(_clock, _log);
        Assert.Equal(RecipeFetchError.NotAllowed, (await fetcher.FetchAsync("user", "https://localhost/", default)).Error);
    }

    [Fact]
    public async Task A_certificate_for_another_name_is_refused()
    {
        var result = await FetchAsync("https://stranger.test/");
        Assert.Equal(RecipeFetchError.Failed, result.Error);
        Assert.Empty(_server.Requests);
    }

    // Only Linux proves this one: macOS does not download through .NET's own client, so there it passes anyway.
    [Fact]
    public async Task A_missing_issuer_is_not_downloaded_from_the_certificate()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/issuer.cer";
        var from = DateTimeOffset.UtcNow.AddDays(-1);
        using var issuerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var issuerRequest = new CertificateRequest("CN=never sent", issuerKey, HashAlgorithmName.SHA256);
        issuerRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var issuer = issuerRequest.CreateSelfSigned(from, from.AddDays(30));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=recipes.test", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(Site);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(null, [url]));
        using var issued = request.Create(issuer, from, from.AddDays(30), RandomNumberGenerator.GetBytes(8));
        using var withKey = issued.CopyWithPrivateKey(key);
        using var leaf = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null);
        // Offline, so that the server side does not follow the address itself.
        _server.Context = SslStreamCertificateContext.Create(leaf, null, offline: true);

        var result = await FetchAsync();
        Assert.False(listener.Pending(), "The fetcher followed the address in the certificate.");
        Assert.Equal(RecipeFetchError.Failed, result.Error);
    }

    [Fact]
    public async Task A_dropped_body_is_not_read_on()
    {
        _server.Page = request => request.Path == "/next" ? Reply.Html("x") : Reply.Redirect("/next") with { Trickle = true };
        Assert.Null((await FetchAsync()).Error);
        // Draining would keep the socket open, and being read, for two seconds after this.
        Assert.All(_sockets, socket => Assert.False(socket.CanRead));
    }

    [Theory]
    [InlineData("https://\u2488.test/")]
    [InlineData("https://a\u2100b.test/")]
    [InlineData("https://\uD800.test/")]
    [InlineData("https://xn--/")]
    [InlineData("https://%/")]
    public async Task An_odd_host_is_a_bad_address(string address) =>
        Assert.Equal(RecipeFetchError.BadAddress, (await FetchAsync(address)).Error);

    [Fact]
    public void No_typed_host_makes_the_check_throw()
    {
        string[] pieces =
        [
            "a", "1", "0", "x", ".", "-", "_", "%", "%2e", "%00", "@", ":", "[", "]", "/", "\\", "?", "#", " ", "\t", "\0",
            "xn--", "\u2488", "\u2100", "\u3002", "\uFF0E", "\uFF11", "\u00AD", "\u200D", "\u0301", "\u05D0", "\u0627",
            "\u00DF", "\uD800", "\uDC00", "\U0001F35C", "\uFFFD", "\uFDFA"
        ];
        var random = new Random(1);
        for (var i = 0; i < 200_000; i++)
        {
            var host = string.Concat(Enumerable.Range(0, random.Next(1, 12)).Select(_ => pieces[random.Next(pieces.Length)]));
            var typed = "https://" + host + (i % 2 == 0 ? ".test/" : "");
            if (RecipePageFetcher.TryNormalize(typed, out var address))
            {
                Assert.True(address is { Scheme: "https", Port: 443, UserInfo: "" }, typed);
                Assert.Equal(UriHostNameType.Dns, address.HostNameType);
                Assert.False(IPAddress.TryParse(address.Host, out _), typed);
            }
        }
    }

    [Fact]
    public async Task Only_the_honest_headers_are_sent()
    {
        using var activity = new System.Diagnostics.Activity("request").Start();
        await FetchAsync();
        Assert.Equal(2, _server.Requests.Count);
        Assert.All(_server.Requests, request =>
        {
            Assert.Equal(["Accept", "Accept-Encoding", "Host", "User-Agent"], request.Headers.Keys.Order());
            Assert.Equal("BuyAndCook/1.0 (recipe import requested by a user)", request.Headers["User-Agent"]);
        });
    }

    // Redirects

    [Fact]
    public async Task Three_redirects_are_followed_and_each_host_is_checked()
    {
        _server.Page = request => request.Path switch
        {
            "/1" => Reply.Redirect("/2", 301),
            "/2" => Reply.Redirect("https://other.test/3", 307),
            "/3" => Reply.Redirect("4", 308),
            _ => Reply.Html("done")
        };
        var result = await FetchAsync("https://recipes.test/1");
        Assert.Equal("done", result.Html);
        Assert.Equal("https://other.test/4", result.Address!.AbsoluteUri);
        Assert.Contains(_server.Requests, request => request is { Path: "/robots.txt", Headers: var headers } && headers["Host"] == "other.test");
    }

    [Theory]
    [InlineData("/1")]
    [InlineData("https://recipes.test/1")]
    public async Task A_loop_stops_after_three_redirects(string location)
    {
        _server.Page = _ => Reply.Redirect(location);
        Assert.Equal(RecipeFetchError.Failed, (await FetchAsync("https://recipes.test/1")).Error);
        Assert.Equal(4, _server.Requests.Count(request => request.Path == "/1"));
    }

    [Theory]
    [InlineData("http://recipes.test/a")]
    [InlineData("https://recipes.test:8080/a")]
    [InlineData("https://user:secret@recipes.test/a")]
    [InlineData("https://127.0.0.1/a")]
    [InlineData("https://[::1]/a")]
    [InlineData("//169.254.169.254/latest/meta-data")]
    [InlineData("file:///etc/passwd")]
    public async Task A_redirect_to_a_forbidden_address_is_refused(string location)
    {
        _server.Page = _ => Reply.Redirect(location);
        Assert.Equal(RecipeFetchError.NotAllowed, (await FetchAsync()).Error);
        Assert.All(_resolved, host => Assert.Equal(Site, host));
    }

    [Fact]
    public async Task A_redirect_to_localhost_is_refused()
    {
        _dns = host => host == "localhost" ? [IPAddress.Loopback, IPAddress.IPv6Loopback] : [Public];
        _server.Page = _ => Reply.Redirect("https://localhost/admin");
        Assert.Equal(RecipeFetchError.NotAllowed, (await FetchAsync()).Error);
        Assert.DoesNotContain(_server.Requests, request => request.Headers["Host"] == "localhost");
    }

    // Responses

    [Theory]
    [InlineData(404, RecipeFetchError.NotFound)]
    [InlineData(410, RecipeFetchError.NotFound)]
    [InlineData(204, RecipeFetchError.Failed)]
    [InlineData(403, RecipeFetchError.Failed)]
    [InlineData(500, RecipeFetchError.Failed)]
    public async Task A_status_maps_to_a_reason(int status, RecipeFetchError expected)
    {
        _server.Page = _ => new Reply(status, "text/html", "x"u8.ToArray());
        Assert.Equal(expected, (await FetchAsync()).Error);
    }

    [Theory]
    [InlineData("application/xhtml+xml", null)]
    [InlineData("TEXT/HTML; charset=utf-8", null)]
    [InlineData("text/html;", null)]
    [InlineData("text/html; charset=utf-8;", null)]
    [InlineData("application/xhtml+xml ; ", null)]
    [InlineData("text/plain;", RecipeFetchError.NotHtml)]
    [InlineData("text/html, text/plain", RecipeFetchError.NotHtml)]
    [InlineData("text/plain", RecipeFetchError.NotHtml)]
    [InlineData("application/json", RecipeFetchError.NotHtml)]
    [InlineData("image/png", RecipeFetchError.NotHtml)]
    [InlineData(null, RecipeFetchError.NotHtml)]
    public async Task Only_html_is_accepted(string? type, RecipeFetchError? expected)
    {
        _server.Page = _ => new Reply(200, type, "<p></p>"u8.ToArray());
        Assert.Equal(expected, (await FetchAsync()).Error);
    }

    [Theory]
    [InlineData(2 * 1024 * 1024, null)]
    [InlineData(2 * 1024 * 1024 + 1, RecipeFetchError.TooLarge)]
    public async Task The_size_limit_holds_with_and_without_a_declared_length(int size, RecipeFetchError? expected)
    {
        foreach (var declare in new[] { true, false })
        {
            _server.Page = _ => new Reply(200, "text/html", new byte[size]) { DeclareLength = declare };
            Assert.Equal(expected, (await FetchAsync()).Error);
        }
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("br")]
    [InlineData("deflate")]
    public async Task A_compression_bomb_stops_at_the_limit(string encoding)
    {
        var bomb = Compress(new byte[64 * 1024 * 1024], encoding);
        Assert.True(bomb.Length < 100_000);
        _server.Page = _ => new Reply(200, "text/html", bomb) { Encoding = encoding };
        Assert.Equal(RecipeFetchError.TooLarge, (await FetchAsync()).Error);
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("br")]
    [InlineData("deflate")]
    public async Task A_compressed_page_is_read(string encoding)
    {
        _server.Page = _ => new Reply(200, "text/html", Compress("привіт"u8.ToArray(), encoding)) { Encoding = encoding };
        Assert.Equal("привіт", (await FetchAsync()).Html);
    }

    [Theory]
    [InlineData("compress")]
    [InlineData("gzip, gzip")]
    public async Task An_encoding_that_cannot_be_undone_fails(string encoding)
    {
        var body = Compress(Compress("x"u8.ToArray(), "gzip"), "gzip");
        _server.Page = _ => new Reply(200, "text/html", body) { Encoding = encoding };
        Assert.Equal(RecipeFetchError.Failed, (await FetchAsync()).Error);
    }

    [Fact]
    public async Task A_slow_body_times_out()
    {
        _server.Page = _ => Reply.Html("start") with { Stall = true };
        var fetch = FetchAsync();
        await _server.Stalled;
        _clock.Expire(TimeSpan.FromSeconds(10));
        Assert.Equal(RecipeFetchError.Timeout, (await fetch).Error);
    }

    [Fact]
    public async Task A_name_that_never_resolves_times_out()
    {
        var asked = new TaskCompletionSource();
        using var fetcher = new RecipePageFetcher(_clock, _log, (_, _) =>
            {
                asked.TrySetResult();
                return new TaskCompletionSource<IPAddress[]>().Task;
            },
            (_, _) => throw new InvalidOperationException(), _server.Root);
        // robots.txt is asked first, and its own shorter limit ends the wait.
        var fetch = fetcher.FetchAsync("user", "https://recipes.test/", default);
        await asked.Task;
        _clock.Expire(TimeSpan.FromSeconds(5));
        Assert.Equal(RecipeFetchError.Robots, (await fetch).Error);
    }

    [Fact]
    public async Task The_caller_can_cancel()
    {
        using var cancellation = new CancellationTokenSource();
        _server.Page = _ =>
        {
            cancellation.Cancel();
            return Reply.Html("x") with { Stall = true };
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Create().FetchAsync("user", "https://recipes.test/", cancellation.Token));
    }

    // Charsets

    [Theory]
    [InlineData("text/html; charset=windows-1251", "")]
    [InlineData("text/html; charset=\"Windows-1251\"", "")]
    [InlineData("text/html; charset=windows-1251;", "")]
    [InlineData("text/html", "<meta charset=\"windows-1251\">")]
    [InlineData("text/html", "<META http-equiv='Content-Type' content='text/html; charset=cp1251'>")]
    [InlineData("text/html; charset=nonsense", "<meta charset=windows-1251>")]
    public async Task Windows_1251_is_decoded(string type, string meta)
    {
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(1251)!;
        _server.Page = _ => new Reply(200, type, encoding.GetBytes(meta + "Борщ із буряком"));
        Assert.Equal(meta + "Борщ із буряком", (await FetchAsync()).Html);
    }

    [Theory]
    [InlineData("text/html")]
    [InlineData("text/html; charset=utf-8")]
    [InlineData("text/html; charset=utf-7")]
    [InlineData("text/html; charset=no-such-thing")]
    public async Task Broken_text_does_not_throw(string type)
    {
        _server.Page = _ => new Reply(200, type, [(byte)'a', 0xff, 0xc3, (byte)'b', 0xd0]);
        var html = (await FetchAsync()).Html!;
        Assert.StartsWith("a\uFFFD", html);
        Assert.Contains('b', html);
    }

    [Fact]
    public async Task A_byte_order_mark_is_not_part_of_the_page()
    {
        _server.Page = _ => new Reply(200, "text/html", [0xef, 0xbb, 0xbf, (byte)'a']);
        Assert.Equal("a", (await FetchAsync()).Html);
    }

    // robots.txt

    [Theory]
    [InlineData("", true)]
    [InlineData("User-agent: *\nDisallow:", true)]
    [InlineData("User-agent: *\nDisallow: /", false)]
    [InlineData("User-agent: *\r\nDisallow: /recipe # comment", false)]
    [InlineData("User-agent: *\nDisallow: /other", true)]
    [InlineData("User-agent: *\nDisallow: /recipe\nAllow: /recipe/борщ", true)]
    [InlineData("User-agent: *\nDisallow: /*?print=", false)]
    [InlineData("User-agent: *\nDisallow: /*.pdf$", true)]
    [InlineData("User-agent: *\nDisallow: /*1$", false)]
    [InlineData("User-agent: *\nDisallow: /recipe$", true)]
    [InlineData("User-agent: *\nDisallow: /recipe/%D0%B1", false)]
    [InlineData("User-agent: other\nDisallow: /", true)]
    [InlineData("User-agent: *\nDisallow: /\n\nUser-agent: buyandcook\nDisallow: /other", true)]
    [InlineData("User-agent: other\nUser-agent: BuyAndCook\nDisallow: /", false)]
    [InlineData("User-agent: BuyAndCook\nDisallow:\n\nUser-agent: *\nDisallow: /", true)]
    public void Robots_rules_are_read(string robots, bool allowed) =>
        Assert.Equal(allowed, RobotsRules.Allows(robots, "/recipe/%D0%B1%D0%BE%D1%80%D1%89?print=1"));

    [Theory]
    [InlineData("/a%2Fb", "/a/b", true)]
    [InlineData("/a/b", "/a%2Fb", true)]
    [InlineData("/a%2fb", "/a%2Fb", false)]
    [InlineData("/a%2A", "/abc", true)]
    [InlineData("/a%2A", "/a*", false)]
    [InlineData("/a%2A", "/a%2a", false)]
    [InlineData("/a%24", "/a", true)]
    [InlineData("/a%24", "/a$b", false)]
    [InlineData("/a$b", "/a$b", false)]
    [InlineData("/%72ecipe", "/recipe", false)]
    [InlineData("/recipe", "/%72ecipe", false)]
    [InlineData("/~cook", "/%7Ecook", false)]
    [InlineData("/борщ", "/%d0%b1%d0%be%d1%80%d1%89", false)]
    [InlineData("/a b", "/a%20b", false)]
    [InlineData("/a?x=1", "/a%3Fx=1", true)]
    public void Only_unreserved_escapes_are_normalised(string rule, string path, bool allowed) =>
        Assert.Equal(allowed, RobotsRules.Allows("User-agent: *\nDisallow: " + rule, path));

    [Fact]
    public async Task A_disallowed_page_is_not_requested()
    {
        _server.Robots = _ => Reply.Text("User-agent: *\nDisallow: /");
        Assert.Equal(RecipeFetchError.Robots, (await FetchAsync()).Error);
        Assert.Equal("/robots.txt", Assert.Single(_server.Requests).Path);
    }

    [Theory]
    [InlineData(401, null)]
    [InlineData(404, null)]
    [InlineData(429, null)]
    [InlineData(500, RecipeFetchError.Robots)]
    [InlineData(503, RecipeFetchError.Robots)]
    public async Task The_status_of_robots_decides(int status, RecipeFetchError? expected)
    {
        _server.Robots = _ => new Reply(status, "text/plain", "User-agent: *\nDisallow: /"u8.ToArray());
        Assert.Equal(expected, (await FetchAsync()).Error);
    }

    [Fact]
    public async Task A_stalled_robots_refuses()
    {
        _server.Robots = _ => Reply.Text("User-agent: *") with { Stall = true };
        var fetch = FetchAsync();
        await _server.Stalled;
        _clock.Expire(TimeSpan.FromSeconds(5));
        Assert.Equal(RecipeFetchError.Robots, (await fetch).Error);
    }

    [Fact]
    public async Task Robots_redirects_are_followed_and_checked()
    {
        _server.Robots = request => request.Path == "/robots.txt"
            ? Reply.Redirect("/real-robots")
            : Reply.Text("User-agent: *\nDisallow: /");
        _server.Page = request => request.Path == "/real-robots" ? Reply.Text("User-agent: *\nDisallow: /") : Reply.Html("x");
        Assert.Equal(RecipeFetchError.Robots, (await FetchAsync()).Error);

        _server.Robots = _ => Reply.Redirect("http://recipes.test/robots.txt");
        Assert.Equal(RecipeFetchError.NotAllowed, (await FetchAsync()).Error);

        _server.Robots = _ => Reply.Redirect("/robots.txt");
        Assert.Equal(RecipeFetchError.Robots, (await FetchAsync()).Error);
    }

    [Fact]
    public async Task A_huge_robots_is_read_only_up_to_the_limit()
    {
        var text = "User-agent: *\n" + new string('#', 600 * 1024) + "\nDisallow: /";
        _server.Robots = _ => Reply.Text(text);
        Assert.Null((await FetchAsync()).Error);
    }

    [Fact]
    public async Task A_rule_cut_by_the_limit_is_not_read()
    {
        // The limit falls after "/b" of a rule that does not cover the page; the half line would.
        const string start = "User-agent: *\n", cut = "\nDisallow: /b";
        var text = start + new string('#', 512 * 1024 - start.Length - cut.Length) + cut + "orshch-old\n";
        _server.Robots = _ => Reply.Text(text);
        Assert.Null((await FetchAsync()).Error);
    }

    // Limits

    [Fact]
    public async Task A_user_gets_ten_fetches_in_ten_minutes()
    {
        var fetcher = Create();
        async Task<RecipeFetchError?> As(string user, string address = "https://recipes.test/") =>
            (await fetcher.FetchAsync(user, address, default)).Error;

        Assert.Equal(RecipeFetchError.BadAddress, await As("a", "http://recipes.test/"));
        for (var i = 0; i < 10; i++)
        {
            Assert.Null(await As("a"));
            _clock.Now += TimeSpan.FromSeconds(1);
        }

        Assert.Equal(RecipeFetchError.Limit, await As("a"));
        Assert.Null(await As("b"));
        _clock.Now += TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(11);
        Assert.Equal(RecipeFetchError.Limit, await As("a"));
        _clock.Now += TimeSpan.FromSeconds(1);
        Assert.Null(await As("a"));
        Assert.Equal(RecipeFetchError.Limit, await As("a"));
    }

    [Fact]
    public async Task Two_fetches_run_at_once()
    {
        var release = new TaskCompletionSource();
        _server.Page = _ => Reply.Html("x") with { After = release.Task };
        var fetcher = Create();
        var running = new[] { "a", "b" }.Select(user => fetcher.FetchAsync(user, "https://recipes.test/", default)).ToArray();
        Assert.Equal(RecipeFetchError.Limit, (await fetcher.FetchAsync("c", "https://recipes.test/", default)).Error);

        release.SetResult();
        Assert.All(await Task.WhenAll(running), result => Assert.Null(result.Error));
        Assert.Null((await fetcher.FetchAsync("c", "https://recipes.test/", default)).Error);
    }

    // Logs

    [Fact]
    public async Task The_log_holds_the_host_and_the_reason_only()
    {
        _server.Page = _ => new Reply(404, "text/html", "page-content"u8.ToArray());
        await FetchAsync("https://recipes.test/private-path?token=private-query");
        _server.Page = _ => Reply.Redirect("http://elsewhere.test/private-target");
        await FetchAsync();
        _dns = _ => [IPAddress.Loopback];
        await FetchAsync("https://recipes.test/private-path");
        await FetchAsync("https://me:private-password@recipes.test/private-path");

        Assert.Equal(
            [
                "Recipe page not fetched from recipes.test: NotFound",
                "Recipe page not fetched from recipes.test: NotAllowed",
                "Recipe page not fetched from recipes.test: NotAllowed",
                "Recipe page not fetched from (invalid): BadAddress"
            ],
            _log.Messages);
    }

    private static byte[] Compress(byte[] data, string encoding)
    {
        var output = new MemoryStream();
        using (Stream compressor = encoding switch
        {
            "br" => new BrotliStream(output, CompressionLevel.Optimal),
            "deflate" => new ZLibStream(output, CompressionLevel.Optimal),
            _ => new GZipStream(output, CompressionLevel.Optimal)
        })
        {
            compressor.Write(data);
        }

        return output.ToArray();
    }

    /// <summary>A clock moved by hand. Its timers fire only when a test says so, however slow the machine is.</summary>
    private sealed class Clock : TimeProvider
    {
        private readonly List<Manual> _timers = [];

        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Manual(this, () => callback(state), dueTime);
            lock (_timers)
            {
                _timers.Add(timer);
            }

            return timer;
        }

        public void Expire(TimeSpan limit)
        {
            Manual[] due;
            lock (_timers)
            {
                due = _timers.Where(timer => timer.Due == limit).ToArray();
            }

            Assert.NotEmpty(due);
            foreach (var timer in due)
            {
                timer.Fire();
            }
        }

        private sealed class Manual(Clock clock, Action fire, TimeSpan due) : ITimer
        {
            public TimeSpan Due { get; private set; } = due;

            public Action Fire => fire;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Due = dueTime;
                return true;
            }

            public void Dispose()
            {
                lock (clock._timers)
                {
                    clock._timers.Remove(this);
                }
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class Recorder : ILogger<RecipePageFetcher>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Assert.Null(exception);
            lock (Messages)
            {
                Messages.Add(formatter(state, exception));
            }
        }
    }

    private sealed record Request(string Path, Dictionary<string, string> Headers);

    private sealed record Reply(int Status, string? Type, byte[] Body)
    {
        public string? Location { get; init; }
        public string? Encoding { get; init; }
        public bool DeclareLength { get; init; } = true;
        public bool Stall { get; init; }
        public bool Trickle { get; init; }
        public Task? After { get; init; }

        public static Reply Html(string body) => new(200, "text/html; charset=utf-8", System.Text.Encoding.UTF8.GetBytes(body));
        public static Reply Text(string body) => new(200, "text/plain", System.Text.Encoding.UTF8.GetBytes(body));
        public static Reply Redirect(string location, int status = 302) => new(status, null, []) { Location = location };
    }

    /// <summary>One request per connection, so every request resolves the name again.</summary>
    private sealed class TlsServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        // Made once: importing a key is slow on macOS.
        private static readonly Lazy<(X509Certificate2 Server, X509Certificate2 Root)> Certificates = new(Issue);

        private readonly X509Certificate2 _certificate = Certificates.Value.Server;
        private readonly TaskCompletionSource _stalled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TlsServer()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = AcceptAsync();
        }

        private static (X509Certificate2, X509Certificate2) Issue()
        {
            var from = DateTimeOffset.UtcNow.AddDays(-1);
            var to = from.AddDays(30);
            using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var rootRequest = new CertificateRequest("CN=test root", rootKey, HashAlgorithmName.SHA256);
            rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            using var root = rootRequest.CreateSelfSigned(from, to);

            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=recipes.test", key, HashAlgorithmName.SHA256);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(Site);
            names.AddDnsName("other.test");
            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
            using var issued = request.Create(root, from, to, [1, 2, 3, 4]);
            using var withKey = issued.CopyWithPrivateKey(key);
            return (X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null),
                X509CertificateLoader.LoadCertificate(root.RawData));
        }

        public int Port { get; }
        public X509Certificate2 Root => Certificates.Value.Root;
        public SslStreamCertificateContext? Context { get; set; }
        public Task Stalled => _stalled.Task;
        public ConcurrentQueue<Request> Requests { get; } = new();
        public Func<Request, Reply> Robots { get; set; } = _ => new Reply(404, null, []);
        public Func<Request, Reply> Page { get; set; } = _ => Reply.Html("<p>Борщ</p>");

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }

        // A body that never ends, until writing to the closed connection fails.
        private async Task TrickleAsync(SslStream stream)
        {
            while (true)
            {
                await stream.WriteAsync("x"u8.ToArray(), _stop.Token);
                await Task.Delay(20, _stop.Token);
            }
        }

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    _ = ServeAsync(await _listener.AcceptTcpClientAsync(_stop.Token));
                }
                catch (Exception) when (_stop.IsCancellationRequested)
                {
                }
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            try
            {
                using var owned = client;
                await using var stream = new SslStream(client.GetStream());
                await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = Context is null ? _certificate : null,
                    ServerCertificateContext = Context
                }, _stop.Token);
                var reader = new StreamReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
                if (await reader.ReadLineAsync(_stop.Token) is not { } first)
                {
                    return;
                }

                var headers = new Dictionary<string, string>();
                while (await reader.ReadLineAsync(_stop.Token) is { Length: > 0 } line)
                {
                    var parts = line.Split(": ", 2);
                    headers[parts[0]] = parts[1];
                }

                var request = new Request(first.Split(' ')[1], headers);
                Requests.Enqueue(request);
                var reply = request.Path == "/robots.txt" ? Robots(request) : Page(request);
                if (reply.After is not null)
                {
                    await reply.After;
                }

                var head = new StringBuilder($"HTTP/1.1 {reply.Status} X\r\n");
                if (!reply.Trickle) head.Append("Connection: close\r\n");
                if (reply.Type is not null) head.Append($"Content-Type: {reply.Type}\r\n");
                if (reply.Location is not null) head.Append($"Location: {reply.Location}\r\n");
                if (reply.Encoding is not null) head.Append($"Content-Encoding: {reply.Encoding}\r\n");
                if (reply.Trickle) head.Append("Content-Length: 10000\r\n");
                else if (reply.Stall) head.Append($"Content-Length: {reply.Body.Length + 1}\r\n");
                else if (reply.DeclareLength && reply.Status != 204) head.Append($"Content-Length: {reply.Body.Length}\r\n");
                await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(head.Append("\r\n").ToString()), _stop.Token);
                await stream.WriteAsync(reply.Body, _stop.Token);
                await stream.FlushAsync(_stop.Token);
                if (reply.Trickle)
                {
                    await TrickleAsync(stream);
                }

                if (reply.Stall)
                {
                    _stalled.TrySetResult();
                    await Task.Delay(Timeout.Infinite, _stop.Token);
                }

                await stream.ShutdownAsync();
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException
                or System.Security.Authentication.AuthenticationException or SocketException or ObjectDisposedException)
            {
                // The client hung up, which many of these tests make it do.
            }
        }
    }
}
