using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using BuyAndCook.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace BuyAndCook.Web.Tests;

public sealed class EmailChangeTests : IDisposable
{
    private const string Old = "cook@example.com";
    private const string New = "chef@example.com";
    private const string Password = "Old-password-1";
    private const string InvalidLink = "Посилання не діє";

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"email-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _app;

    public EmailChangeTests() => _app = Start();

    private WebApplicationFactory<Program> Start(Action<IWebHostBuilder>? configure = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Database:Path", _path);
            builder.UseSetting("SilpoMcp:UseStub", "true");
            builder.UseSetting("SilpoMcp:PublicUrl", "");
            builder.UseSetting("Email:UseStub", "true");
            builder.UseSetting("Email:BrevoApiKey", "");
            builder.UseSetting("RateLimits:AuthPerMinute", "1000");
            configure?.Invoke(builder);
        });

    public void Dispose()
    {
        _app.Dispose();
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private static HttpClient Client(WebApplicationFactory<Program> app) =>
        app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, params (string Name, string Value)[] fields)
    {
        // The token is bound to whoever is signed in: /help has a form with it for guests and users alike.
        var page = await client.GetStringAsync("/help");
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        if (token == "")
        {
            token = Regex.Match(await client.GetStringAsync("/login"), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        }

        var form = fields.ToDictionary(field => field.Name, field => field.Value);
        form["__RequestVerificationToken"] = token;
        return await client.PostAsync(url, new FormUrlEncodedContent(form));
    }

    private static Task<HttpResponseMessage> ChangeAsync(HttpClient client, string email = New, string password = Password) =>
        PostAsync(client, "/account/change-email", ("email", email), ("password", password));

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, string code) =>
        PostAsync(client, "/account/confirm-email", ("code", code));

    private static string To(HttpResponseMessage response) => response.Headers.Location!.OriginalString;

    private static async Task<string> PageAsync(HttpClient client, string url) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(url));

    private static async Task<T> UsersAsync<T>(WebApplicationFactory<Program> app, Func<UserManager<IdentityUser>, Task<T>> work)
    {
        using var scope = app.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>());
    }

    private static Task<IdentityUser> CreateAsync(WebApplicationFactory<Program> app, string email = Old, string? password = Password) =>
        UsersAsync(app, async users =>
        {
            var user = new IdentityUser { UserName = email, Email = email };
            var result = password == null ? await users.CreateAsync(user) : await users.CreateAsync(user, password);
            Assert.True(result.Succeeded);
            return user;
        });

    private static Task<(string Email, string Name)> StoredAsync(WebApplicationFactory<Program> app, string id) =>
        UsersAsync(app, async users =>
        {
            var user = (await users.FindByIdAsync(id))!;
            return (user.Email!, user.UserName!);
        });

    private static async Task<HttpClient> SignedInAsync(WebApplicationFactory<Program> app, string email = Old, string password = Password)
    {
        var client = Client(app);
        var response = await PostAsync(client, "/account/login", ("email", email), ("password", password));
        Assert.Equal("/", To(response));
        return client;
    }

    private static async Task<bool> SignsInAsync(WebApplicationFactory<Program> app, string email) =>
        To(await PostAsync(Client(app), "/account/login", ("email", email), ("password", Password))) == "/";

    private static async Task<Letter> LetterAsync(WebApplicationFactory<Program> app, string email = New)
    {
        var mailer = app.Services.GetRequiredService<StubMailer>();
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (mailer.Letters.LastOrDefault(letter => letter.To == email) is { } letter)
            {
                return letter;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException("No letter.");
    }

    private static string Code(Letter letter) => Regex.Match(letter.Text, @"/confirm-email\?code=([\w-]+)").Groups[1].Value;

    private static async Task<string> RequestAsync(WebApplicationFactory<Program> app, HttpClient client, string email = New)
    {
        Assert.Equal("/profile?sent=1", To(await ChangeAsync(client, email)));
        return Code(await LetterAsync(app, email));
    }

    // The queue is sent in order: once this later letter is there, nothing more can come from before it.
    private async Task<string[]> SentToAsync()
    {
        await CreateAsync(_app, "last@example.com");
        await PostAsync(Client(_app), "/account/forgot-password", ("email", "last@example.com"));
        await LetterAsync(_app, "last@example.com");
        return _app.Services.GetRequiredService<StubMailer>().Letters.Select(letter => letter.To)
            .Where(to => to != "last@example.com").ToArray();
    }

    [Fact]
    public async Task A_guest_is_sent_to_sign_in_and_comes_back_with_the_code()
    {
        var client = Client(_app);

        Assert.StartsWith("http://localhost/login?ReturnUrl=%2Fprofile", To(await client.GetAsync("/profile")));
        var confirm = To(await client.GetAsync("/confirm-email?code=abc-DEF_1"));
        Assert.Equal("http://localhost/login?ReturnUrl=%2Fconfirm-email%3Fcode%3Dabc-DEF_1", confirm);

        await CreateAsync(_app);
        var back = await PostAsync(client, "/account/login", ("email", Old), ("password", Password),
            ("returnUrl", "/confirm-email?code=abc-DEF_1"));
        Assert.Equal("/confirm-email?code=abc-DEF_1", To(back));
    }

    [Fact]
    public async Task The_email_and_the_user_name_change_together_only_after_the_link()
    {
        var clock = new ShiftedClock();
        using var app = Start(builder => builder.ConfigureTestServices(services =>
            services.Configure<SecurityStampValidatorOptions>(options => options.TimeProvider = clock)));
        var user = await CreateAsync(app);
        var browser = await SignedInAsync(app);
        var elsewhere = await SignedInAsync(app);
        var resets = app.Services.GetRequiredService<PasswordResets>();
        var api = app.CreateClient();
        var tokens = await (await api.PostAsJsonAsync("/api/auth/login", new { email = Old, password = Password }))
            .Content.ReadFromJsonAsync<JsonElement>();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/plan")).StatusCode);

        var code = await RequestAsync(app, browser);
        var letter = await LetterAsync(app);
        Assert.DoesNotContain(Old, letter.Text + letter.Html);
        Assert.Contains("1 годину", letter.Text);
        var sent = await PageAsync(browser, "/profile?sent=1");
        Assert.Contains("працює старий email", sent);
        Assert.Contains("Перевір спам", sent);

        var page = await browser.GetAsync($"/confirm-email?code={code}");
        Assert.Equal("no-referrer", page.Headers.GetValues("Referrer-Policy").Single());
        Assert.True(page.Headers.CacheControl!.NoStore);
        var html = WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Assert.Contains("action=\"/account/confirm-email\"", html);
        Assert.Contains(New, html);
        // Opening the link changed nothing.
        Assert.Equal((Old, Old), await StoredAsync(app, user.Id));
        Assert.True(await SignsInAsync(app, Old));
        Assert.False(await SignsInAsync(app, New));

        var before = resets.Last;
        var done = await ConfirmAsync(browser, code);
        // Open pages are told to ask again.
        Assert.True(resets.Last > before);

        Assert.Equal("/profile?changed=1", To(done));
        Assert.Equal((New, New), await StoredAsync(app, user.Id));
        Assert.True(await SignsInAsync(app, New));
        Assert.False(await SignsInAsync(app, Old));
        // This browser stays signed in, other cookies and the app's tokens do not. The cookie is checked after a minute.
        clock.Shift = TimeSpan.FromSeconds(90);
        Assert.Equal(HttpStatusCode.Redirect, (await elsewhere.GetAsync("/profile")).StatusCode);
        Assert.Contains(New, await PageAsync(browser, "/profile?changed=1"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.GetAsync("/api/plan")).StatusCode);

        Assert.Contains(InvalidLink, await PageAsync(browser, $"/confirm-email?code={code}"));
        Assert.Equal("/confirm-email?error=link", To(await ConfirmAsync(browser, code)));
    }

    [Fact]
    public async Task A_taken_address_is_answered_like_a_free_one_and_gets_no_letter()
    {
        await CreateAsync(_app);
        await CreateAsync(_app, "taken@example.com");
        await CreateAsync(_app, "free-asker@example.com");

        async Task<string> AnswerAsync(string from, string to)
        {
            var client = await SignedInAsync(_app, from);
            var response = await ChangeAsync(client, to);
            var page = await PageAsync(client, To(response));
            var again = await ChangeAsync(client, to);
            // Blazor's state blob and the antiforgery token differ in every response.
            page = Regex.Replace(page.Replace(from, "me"), "<!--Blazor.*?-->|value=\"CfDJ8[^\"]*\"", "");
            return $"{To(response)} {To(again)} {page}";
        }

        var taken = await AnswerAsync(Old, "taken@example.com");
        var free = await AnswerAsync("free-asker@example.com", New);

        Assert.Equal(free, taken);
        // Both used their place: the limit tells nothing either.
        Assert.StartsWith("/profile?sent=1 /profile?error=wait ", taken);
        Assert.Equal([New], await SentToAsync());
    }

    [Fact]
    public async Task A_wrong_password_changes_nothing_and_keeps_the_typed_address()
    {
        await CreateAsync(_app);
        var client = await SignedInAsync(_app);

        var refused = await ChangeAsync(client, password: "wrong-password");

        Assert.Equal("/profile?error=password", To(refused));
        var cookie = refused.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("login-email="));
        Assert.Contains("path=/profile", cookie);
        Assert.DoesNotContain("chef", cookie);
        var page = await PageAsync(client, To(refused));
        Assert.Contains("Неправильний пароль.", page);
        Assert.Contains($"value=\"{New}\"", page);
        Assert.DoesNotContain("wrong-password", page);
        Assert.DoesNotContain(New, await PageAsync(client, "/profile"));
        Assert.Empty(await SentToAsync());

        for (var attempt = 0; attempt < 4; attempt++)
        {
            await ChangeAsync(client, password: "wrong-password");
        }

        Assert.Equal("/profile?error=locked", To(await ChangeAsync(client)));
    }

    [Theory]
    [InlineData("not-an-address", "email")]
    [InlineData("o'brien@example.com", "email")]
    [InlineData("two words@example.com", "email")]
    [InlineData("", "email")]
    [InlineData("COOK@example.com", "same")]
    public async Task An_address_that_cannot_be_used_is_refused(string email, string error)
    {
        await CreateAsync(_app);
        var client = await SignedInAsync(_app);

        Assert.Equal($"/profile?error={error}", To(await ChangeAsync(client, email)));
        Assert.Equal($"/profile?error=email", To(await ChangeAsync(client, new string('a', 250) + "@x.com.ua")));
        Assert.Empty(await SentToAsync());
    }

    [Fact]
    public async Task Another_account_cannot_confirm_and_a_damaged_code_does_not_work()
    {
        var user = await CreateAsync(_app);
        var other = await CreateAsync(_app, "other@example.com");
        var code = await RequestAsync(_app, await SignedInAsync(_app));
        var stranger = await SignedInAsync(_app, "other@example.com");

        foreach (var bad in new[] { code, "abc", "%%%", "" })
        {
            var page = await PageAsync(stranger, $"/confirm-email?code={Uri.EscapeDataString(bad)}");
            Assert.Contains(InvalidLink, page);
            Assert.DoesNotContain(New, page);
            Assert.Contains("href=\"/profile\"", page);
            Assert.Equal("/confirm-email?error=link", To(await ConfirmAsync(stranger, bad)));
        }

        Assert.Equal((Old, Old), await StoredAsync(_app, user.Id));
        Assert.Equal(("other@example.com", "other@example.com"), await StoredAsync(_app, other.Id));
    }

    [Fact]
    public async Task A_change_of_password_ends_a_waiting_link()
    {
        var user = await CreateAsync(_app);
        var code = await RequestAsync(_app, await SignedInAsync(_app));
        await UsersAsync(_app, async users =>
            await users.ChangePasswordAsync((await users.FindByIdAsync(user.Id))!, Password, "Other-password-9"));
        var client = await SignedInAsync(_app, password: "Other-password-9");

        Assert.Equal("/confirm-email?error=link", To(await ConfirmAsync(client, code)));
        Assert.Equal((Old, Old), await StoredAsync(_app, user.Id));
    }

    [Fact]
    public async Task A_link_lives_for_one_hour()
    {
        using var app = Start(builder => builder.ConfigureTestServices(services =>
            services.Configure<PasswordResetTokenProviderOptions>(options => options.TokenLifespan = TimeSpan.FromMinutes(-1))));
        await CreateAsync(app);
        var client = await SignedInAsync(app);
        var code = await RequestAsync(app, client);

        Assert.Contains(InvalidLink, await PageAsync(client, $"/confirm-email?code={code}"));
        Assert.Equal("/confirm-email?error=link", To(await ConfirmAsync(client, code)));
    }

    [Theory]
    [InlineData(false)]
    // Registered between the check and the save: only the unique index notices.
    [InlineData(true)]
    public async Task An_address_taken_meanwhile_changes_nothing(bool race)
    {
        using var app = Start(builder => builder.ConfigureTestServices(services =>
        {
            if (race)
            {
                services.RemoveAll<IUserValidator<IdentityUser>>();
            }
        }));
        var user = await CreateAsync(app);
        var client = await SignedInAsync(app);
        var code = await RequestAsync(app, client);
        await CreateAsync(app, New);

        var response = await ConfirmAsync(client, code);

        Assert.Equal("/confirm-email?error=taken", To(response));
        Assert.Contains("вже зайнято", await PageAsync(client, To(response)));
        Assert.Equal((Old, Old), await StoredAsync(app, user.Id));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/profile")).StatusCode);
    }

    [Fact]
    public async Task A_letter_that_was_refused_gives_its_place_back()
    {
        var logs = new Logs();
        using var app = Start(builder => builder
            .ConfigureLogging(logging => logging.AddProvider(logs))
            .ConfigureTestServices(services => services.AddSingleton<IMailer, RefusingMailer>()));
        await CreateAsync(app);
        var client = await SignedInAsync(app);

        Assert.Equal("/profile?sent=1", To(await ChangeAsync(client)));
        for (var attempt = 0; attempt < 200 && !logs.Lines.Any(line => line.Contains("letter was not sent")); attempt++)
        {
            await Task.Delay(25);
        }

        await Task.Delay(100);
        Assert.Equal("/profile?sent=1", To(await ChangeAsync(client)));
    }

    [Fact]
    public async Task No_address_reaches_the_log()
    {
        var logs = new Logs();
        using var app = Start(builder => builder.ConfigureLogging(logging => logging.AddProvider(logs)));
        await CreateAsync(app);
        var client = await SignedInAsync(app);
        var code = await RequestAsync(app, client);

        await ConfirmAsync(client, code);
        await ConfirmAsync(client, code);

        Assert.NotEmpty(logs.Lines);
        foreach (var secret in new[] { Old, New, "CHEF@", Password })
        {
            Assert.DoesNotContain(logs.Lines, line => line.Contains(secret, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task A_provider_only_account_is_told_to_add_a_password_first()
    {
        await CreateAsync(_app);
        var client = await SignedInAsync(_app);
        // Behind the back of the cookie: the stamp stays, so the post gets as far as the password check.
        using var scope = _app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var user = (await users.FindByEmailAsync(Old))!;
        user.PasswordHash = null;
        Assert.True((await users.UpdateAsync(user)).Succeeded);

        var page = await PageAsync(client, "/profile");
        Assert.Contains("Щоб змінити email, спочатку додай пароль.", page);
        Assert.Contains("href=\"/set-password\"", page);
        Assert.DoesNotContain("action=\"/account/change-email\"", page);
        Assert.Equal("/profile", To(await ChangeAsync(client)));
        Assert.Empty(await SentToAsync());
    }

    [Fact]
    public async Task Without_mail_nothing_about_changing_email_is_shown()
    {
        using var app = Start(builder => builder.UseSetting("Email:UseStub", "false"));
        await CreateAsync(app);
        var client = await SignedInAsync(app);

        var page = await PageAsync(client, "/profile");

        Assert.Contains(Old, page);
        Assert.DoesNotContain("Новий email", page);
        Assert.DoesNotContain("змінити email", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("href=\"/forgot-password\"", page);
        Assert.DoesNotContain("Email для входу можна змінити", await PageAsync(client, "/help"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/confirm-email?code=x")).StatusCode);
        Assert.False((await ChangeAsync(client)).IsSuccessStatusCode);
    }

    [Theory]
    [InlineData("/account/change-email", "/profile?error=limit")]
    [InlineData("/account/confirm-email", "/confirm-email?error=limit")]
    public async Task A_limited_post_is_answered_on_its_own_page(string url, string expected)
    {
        using var app = Start(builder => builder.UseSetting("RateLimits:AuthPerMinute", "1"));
        var client = Client(app);
        await client.PostAsync(url, new FormUrlEncodedContent([]));

        Assert.Equal(expected, To(await client.PostAsync(url, new FormUrlEncodedContent([]))));
    }

    [Fact]
    public async Task The_posts_need_the_antiforgery_token()
    {
        await CreateAsync(_app);
        var client = await SignedInAsync(_app);

        foreach (var url in new[] { "/account/change-email", "/account/confirm-email" })
        {
            var response = await client.PostAsync(url, new FormUrlEncodedContent(
                new Dictionary<string, string> { ["email"] = New, ["password"] = Password }));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task The_identity_api_cannot_change_the_address()
    {
        var user = await CreateAsync(_app);
        var api = _app.CreateClient();
        var tokens = await (await api.PostAsJsonAsync("/api/auth/login", new { email = Old, password = Password }))
            .Content.ReadFromJsonAsync<JsonElement>();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("accessToken").GetString());

        // Its letter goes to a sender that does nothing, so its code never leaves the server.
        await api.PostAsJsonAsync("/api/auth/manage/info", new { newEmail = New });

        Assert.Equal((Old, Old), await StoredAsync(_app, user.Id));
        Assert.IsType<NoOpEmailSender>(_app.Services.GetRequiredService<IEmailSender>());
    }

    [Fact]
    public async Task Only_a_signed_in_person_gets_the_link_to_the_profile()
    {
        await CreateAsync(_app);
        var client = await SignedInAsync(_app);

        foreach (var url in new[] { "/", "/help", "/calendar", "/saved", "/menus", "/recipes/new", "/silpo" })
        {
            Assert.Contains("href=\"/profile\"", await PageAsync(client, url));
        }

        foreach (var url in new[] { "/", "/help", "/menus" })
        {
            Assert.DoesNotContain("href=\"/profile\"", await PageAsync(Client(_app), url));
        }
    }

    private sealed class ShiftedClock : TimeProvider
    {
        public TimeSpan Shift { get; set; }

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Shift;
    }

    private sealed class RefusingMailer : IMailer
    {
        public Task SendAsync(Letter letter, CancellationToken cancellationToken) =>
            throw new HttpRequestException("refused", null, HttpStatusCode.BadRequest);
    }

    private sealed class Logs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Enqueue(formatter(state, exception) + exception);

        public void Dispose()
        {
        }
    }
}
