using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using BuyAndCook.Web.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BuyAndCook.Web.Tests;

public sealed class PasswordResetTests : IDisposable
{
    private const string Email = "cook@example.com";
    private const string Password = "Old-password-1";
    private const string NewPassword = "New-password-2";
    private const string InvalidLink = "Посилання не діє";

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"reset-{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _app;

    public PasswordResetTests() => _app = Start();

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
        var page = await client.GetStringAsync("/login");
        var form = fields.ToDictionary(field => field.Name, field => field.Value);
        form["__RequestVerificationToken"] = Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        return await client.PostAsync(url, new FormUrlEncodedContent(form));
    }

    private static Task<HttpResponseMessage> ForgotAsync(HttpClient client, string email = Email) =>
        PostAsync(client, "/account/forgot-password", ("email", email));

    private static Task<HttpResponseMessage> ResetAsync(HttpClient client, (string Id, string Code) link, string password = NewPassword) =>
        PostAsync(client, "/account/reset-password", ("id", link.Id), ("code", link.Code), ("password", password));

    private static async Task<HttpResponseMessage> SignInAsync(HttpClient client, string password, string email = Email) =>
        await PostAsync(client, "/account/login", ("email", email), ("password", password));

    private static async Task<T> UsersAsync<T>(WebApplicationFactory<Program> app, Func<UserManager<IdentityUser>, Task<T>> work)
    {
        using var scope = app.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>());
    }

    private static Task<IdentityUser> CreateAsync(WebApplicationFactory<Program> app, string email = Email, string? password = Password) =>
        UsersAsync(app, async users =>
        {
            var user = new IdentityUser { UserName = email, Email = email };
            var result = password == null ? await users.CreateAsync(user) : await users.CreateAsync(user, password);
            Assert.True(result.Succeeded);
            return user;
        });

    private static Task<IdentityUser> FindAsync(WebApplicationFactory<Program> app, string email = Email) =>
        UsersAsync(app, async users => (await users.FindByEmailAsync(email))!);

    private static async Task<Letter> LetterAsync(WebApplicationFactory<Program> app, string email = Email)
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

    private static (string Url, string Id, string Code) Link(Letter letter)
    {
        var match = Regex.Match(letter.Text, @"(\S+)/reset-password\?id=([^&\s]+)&code=(\S+)");
        return (match.Value, match.Groups[2].Value, match.Groups[3].Value);
    }

    private static async Task<(string Id, string Code)> RequestLinkAsync(WebApplicationFactory<Program> app, string email = Email)
    {
        await ForgotAsync(Client(app), email);
        var link = Link(await LetterAsync(app, email));
        return (link.Id, link.Code);
    }

    private static async Task<string> PageAsync(HttpClient client, string url) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(url));

    private static string ResetUrl((string Id, string Code) link) => $"/reset-password?id={link.Id}&code={link.Code}";

    private static async Task<string> AnswerAsync(WebApplicationFactory<Program> app, string email)
    {
        var client = Client(app);
        var response = await ForgotAsync(client, email);
        var page = await PageAsync(client, response.Headers.Location!.OriginalString);
        Assert.Contains("Якщо такий акаунт є, ми надіслали листа", page);
        Assert.DoesNotContain(email, page);
        // Blazor's own state blob is encrypted afresh for every response.
        return $"{(int)response.StatusCode} {response.Headers.Location} {Regex.Replace(page, "<!--Blazor.*?-->", "")}";
    }

    [Fact]
    public async Task The_answer_is_the_same_for_every_address()
    {
        await CreateAsync(_app);
        await CreateAsync(_app, "social@example.com", password: null);

        var unknown = await AnswerAsync(_app, "nobody@example.com");
        Assert.Equal(unknown, await AnswerAsync(_app, Email));
        Assert.Equal(unknown, await AnswerAsync(_app, "social@example.com"));
        // The second letter for the same account is over the limit.
        Assert.Equal(unknown, await AnswerAsync(_app, Email));

        // The queue is sent in order, so this letter comes after everything above.
        await CreateAsync(_app, "last@example.com");
        await ForgotAsync(Client(_app), "last@example.com");
        await LetterAsync(_app, "last@example.com");
        Assert.Equal([Email, "social@example.com", "last@example.com"],
            _app.Services.GetRequiredService<StubMailer>().Letters.Select(letter => letter.To));

        using var down = Start(builder => builder.ConfigureTestServices(services => services.AddSingleton<IMailer, BrokenMailer>()));
        Assert.Equal(unknown, await AnswerAsync(down, "social@example.com"));
    }

    [Fact]
    public async Task The_answer_does_not_wait_for_the_letter()
    {
        await CreateAsync(_app);
        using var app = Start(builder => builder.ConfigureTestServices(services => services.AddSingleton<IMailer, HangingMailer>()));

        await AnswerAsync(app, Email).WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_post_without_the_antiforgery_token_sends_nothing()
    {
        await CreateAsync(_app);

        var response = await Client(_app).PostAsync("/account/forgot-password",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["email"] = Email }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await CreateAsync(_app, "last@example.com");
        await RequestLinkAsync(_app, "last@example.com");
        Assert.Single(_app.Services.GetRequiredService<StubMailer>().Letters);
    }

    [Theory]
    [InlineData("", "http://localhost:5165/reset-password?")]
    [InlineData("https://cook.example/", "https://cook.example/reset-password?")]
    public async Task The_link_never_comes_from_the_Host_header(string publicUrl, string expected)
    {
        using var app = Start(builder => builder.UseSetting("SilpoMcp:PublicUrl", publicUrl));
        await CreateAsync(app);
        var client = Client(app);
        client.DefaultRequestHeaders.Host = "evil.example";
        client.DefaultRequestHeaders.Add("X-Forwarded-Host", "evil.example");

        await ForgotAsync(client);
        var letter = await LetterAsync(app);

        Assert.StartsWith(expected, Link(letter).Url);
        Assert.DoesNotContain("evil", letter.Text + letter.Html);
        Assert.Single(Regex.Matches(letter.Html, "href="));
        Assert.DoesNotContain("<img", letter.Html);
        Assert.Contains("1 годину", letter.Text);
        Assert.Contains("Якщо це не ти", letter.Text);
    }

    [Fact]
    public async Task A_reset_changes_the_password_once_and_frees_the_account()
    {
        await CreateAsync(_app);
        for (var attempt = 0; attempt < 6; attempt++)
        {
            await SignInAsync(Client(_app), "wrong-password");
        }

        Assert.NotNull((await FindAsync(_app)).LockoutEnd);
        var link = await RequestLinkAsync(_app);
        var client = Client(_app);

        var page = await client.GetAsync(ResetUrl(link));
        Assert.Equal("no-referrer", page.Headers.GetValues("Referrer-Policy").Single());
        Assert.True(page.Headers.CacheControl!.NoStore);
        Assert.Contains("action=\"/account/reset-password\"", await page.Content.ReadAsStringAsync());

        var done = await ResetAsync(client, link);

        Assert.Equal("/login?reset=done", done.Headers.Location!.OriginalString);
        Assert.Contains("Пароль змінено. Увійди з новим паролем.", await PageAsync(client, "/login?reset=done"));
        var user = await FindAsync(_app);
        Assert.True(user.EmailConfirmed);
        Assert.Null(user.LockoutEnd);
        Assert.Equal(0, user.AccessFailedCount);
        Assert.Equal("/", (await SignInAsync(Client(_app), NewPassword)).Headers.Location!.OriginalString);
        Assert.StartsWith("/login?error=login", (await SignInAsync(Client(_app), Password)).Headers.Location!.OriginalString);

        // Used: the page says so and the post changes nothing.
        Assert.Contains(InvalidLink, await PageAsync(client, ResetUrl(link)));
        Assert.Equal("/reset-password?error=link", (await ResetAsync(client, link, "Third-password-3")).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_short_password_keeps_the_link_on_its_own_page()
    {
        await CreateAsync(_app);
        var link = await RequestLinkAsync(_app);
        var client = Client(_app);

        var failed = await ResetAsync(client, link, "short");

        Assert.Equal($"{ResetUrl(link)}&error=password", failed.Headers.Location!.OriginalString);
        Assert.Contains("Пароль має містити щонайменше 8 символів.", await PageAsync(client, failed.Headers.Location.OriginalString));
        Assert.False((await FindAsync(_app)).EmailConfirmed);
        Assert.Equal("/login?reset=done", (await ResetAsync(client, link)).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_link_works_only_for_its_own_account_and_in_one_piece()
    {
        await CreateAsync(_app);
        var other = await CreateAsync(_app, "other@example.com");
        var link = await RequestLinkAsync(_app);
        var client = Client(_app);

        foreach (var bad in new[] { (other.Id, link.Code), ("nobody", link.Code), (link.Id, "%%%"), (link.Id, "YWJj"), (link.Id, "") })
        {
            Assert.Equal("/reset-password?error=link", (await ResetAsync(client, bad)).Headers.Location!.OriginalString);
            var page = await PageAsync(client, $"/reset-password?id={bad.Item1}&code={Uri.EscapeDataString(bad.Item2)}");
            Assert.Contains(InvalidLink, page);
            Assert.Contains("href=\"/forgot-password\"", page);
        }

        Assert.Contains(InvalidLink, await PageAsync(client, "/reset-password"));
        Assert.Equal("/", (await SignInAsync(Client(_app), Password, "other@example.com")).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_link_lives_for_one_hour_and_other_tokens_keep_their_day()
    {
        Assert.Equal(TimeSpan.FromHours(1), _app.Services.GetRequiredService<IOptions<PasswordResetTokenProviderOptions>>().Value.TokenLifespan);
        Assert.Equal(TimeSpan.FromDays(1), _app.Services.GetRequiredService<IOptions<DataProtectionTokenProviderOptions>>().Value.TokenLifespan);

        using var app = Start(builder => builder.ConfigureTestServices(services =>
            services.Configure<PasswordResetTokenProviderOptions>(options => options.TokenLifespan = TimeSpan.FromMinutes(-1))));
        await CreateAsync(app);
        var link = await RequestLinkAsync(app);
        var client = Client(app);

        Assert.Contains(InvalidLink, await PageAsync(client, ResetUrl(link)));
        Assert.Equal("/reset-password?error=link", (await ResetAsync(client, link)).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_reset_ends_old_sessions_and_tokens()
    {
        var clock = new ShiftedClock();
        using var app = Start(builder => builder.ConfigureTestServices(services =>
            services.Configure<SecurityStampValidatorOptions>(options => options.TimeProvider = clock)));
        await CreateAsync(app);
        var browser = Client(app);
        await SignInAsync(browser, Password);
        var api = app.CreateClient();
        var tokens = await (await api.PostAsJsonAsync("/api/auth/login", new { email = Email, password = Password }))
            .Content.ReadFromJsonAsync<JsonElement>();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/calendar")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/plan")).StatusCode);
        var link = await RequestLinkAsync(app);

        await ResetAsync(Client(app), link);

        Assert.Equal(HttpStatusCode.Unauthorized, (await api.GetAsync("/api/plan")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.GetAsync("/api/recipes/plov-pork")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.PostAsJsonAsync("/api/auth/refresh",
            new { refreshToken = tokens.GetProperty("refreshToken").GetString() })).StatusCode);
        // The cookie is checked again after a minute, not after Identity's default 30.
        clock.Shift = TimeSpan.FromSeconds(90);
        Assert.StartsWith("http://localhost/login", (await browser.GetAsync("/calendar")).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task An_open_page_loses_its_user_after_a_reset()
    {
        var user = await CreateAsync(_app);
        using var scope = _app.Services.CreateScope();
        var provider = scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>();
        var principal = await scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>().CreateUserPrincipalAsync(user);
        Assert.True(await ValidAsync((StampAuthenticationStateProvider)provider, principal));

        await ResetAsync(Client(_app), await RequestLinkAsync(_app));

        Assert.False(await ValidAsync((StampAuthenticationStateProvider)provider, principal));
    }

    private static async Task<HttpClient> ApiAsync(WebApplicationFactory<Program> app, string password)
    {
        var api = app.CreateClient();
        var tokens = await (await api.PostAsJsonAsync("/api/auth/login", new { email = Email, password }))
            .Content.ReadFromJsonAsync<JsonElement>();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("accessToken").GetString());
        return api;
    }

    [Fact]
    public async Task An_old_token_cannot_manage_the_account_after_a_reset()
    {
        await CreateAsync(_app);
        var old = await ApiAsync(_app, Password);
        Assert.Equal(HttpStatusCode.OK, (await old.GetAsync("/api/auth/manage/info")).StatusCode);

        await ResetAsync(Client(_app), await RequestLinkAsync(_app));

        Assert.Equal(HttpStatusCode.Unauthorized, (await old.GetAsync("/api/auth/manage/info")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await old.PostAsJsonAsync("/api/auth/manage/2fa", new { resetSharedKey = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await old.PostAsJsonAsync("/api/auth/manage/info",
            new { oldPassword = NewPassword, newPassword = "Third-password-3" })).StatusCode);
        var fresh = await ApiAsync(_app, NewPassword);
        Assert.Equal(HttpStatusCode.OK, (await fresh.GetAsync("/api/auth/manage/info")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fresh.PostAsJsonAsync("/api/auth/manage/2fa", new { })).StatusCode);
    }

    private static Task<IdentityUser> TwoFactorAsync(WebApplicationFactory<Program> app, bool confirmed) =>
        UsersAsync(app, async users =>
        {
            var user = (await users.FindByEmailAsync(Email))!;
            user.EmailConfirmed = confirmed;
            Assert.True((await users.ResetAuthenticatorKeyAsync(user)).Succeeded);
            await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 3);
            Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
            return user;
        });

    private static Task<(bool TwoFactor, bool Key, int Codes, bool Confirmed)> FactorsAsync(WebApplicationFactory<Program> app) =>
        UsersAsync(app, async users =>
        {
            var user = (await users.FindByEmailAsync(Email))!;
            return (user.TwoFactorEnabled, await users.GetAuthenticatorKeyAsync(user) != null,
                await users.CountRecoveryCodesAsync(user), user.EmailConfirmed);
        });

    [Fact]
    public async Task A_first_proof_of_the_address_removes_the_second_factor_in_one_write()
    {
        var logs = new Logs();
        using var app = Start(builder => builder.ConfigureLogging(logging => logging.AddProvider(logs)));
        await CreateAsync(app);
        await TwoFactorAsync(app, confirmed: false);
        var link = await RequestLinkAsync(app);

        await ResetAsync(Client(app), link, "short");
        await ResetAsync(Client(app), (link.Id, "YWJj"));
        Assert.Equal((true, true, 3, false), await FactorsAsync(app));

        logs.Lines.Clear();
        var done = await ResetAsync(Client(app), link);

        Assert.Equal("/login?reset=done", done.Headers.Location!.OriginalString);
        Assert.Single(logs.Lines, line => line.Contains("UPDATE \"AspNetUsers\""));
        Assert.Equal((false, false, 0, true), await FactorsAsync(app));
        Assert.Equal("/", (await SignInAsync(Client(app), NewPassword)).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_proven_account_keeps_its_second_factor_and_is_told()
    {
        await CreateAsync(_app);
        await TwoFactorAsync(_app, confirmed: true);
        var client = Client(_app);

        var done = await ResetAsync(client, await RequestLinkAsync(_app));

        Assert.Equal("/login?reset=two-factor", done.Headers.Location!.OriginalString);
        Assert.Contains("увійти тут не вийде", await PageAsync(client, "/login?reset=two-factor"));
        Assert.Equal((true, true, 3, true), await FactorsAsync(_app));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task A_first_proof_of_the_address_removes_the_linked_providers(bool confirmed, int left)
    {
        await CreateAsync(_app);
        await UsersAsync(_app, async users =>
        {
            var user = (await users.FindByEmailAsync(Email))!;
            user.EmailConfirmed = confirmed;
            return await users.AddLoginAsync(user, new UserLoginInfo("Facebook", "stranger", "Facebook"));
        });
        Task<int> LoginsAsync() => UsersAsync(_app, async users => (await users.GetLoginsAsync((await users.FindByEmailAsync(Email))!)).Count);
        var link = await RequestLinkAsync(_app);

        await ResetAsync(Client(_app), link, "short");
        Assert.Equal(1, await LoginsAsync());

        await ResetAsync(Client(_app), link);
        Assert.Equal(left, await LoginsAsync());
    }

    private static Task<bool> ValidAsync(StampAuthenticationStateProvider provider, ClaimsPrincipal principal,
        CancellationToken cancellationToken = default) =>
        (Task<bool>)typeof(StampAuthenticationStateProvider)
            .GetMethod("ValidateAuthenticationStateAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(provider, [new AuthenticationState(principal), cancellationToken])!;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cancelled_check_of_an_open_page_is_decided_by_the_state_that_replaced_it(bool signedInAgain)
    {
        await CreateAsync(_app);
        async Task<ClaimsPrincipal> SignedInAsync()
        {
            using var own = _app.Services.CreateScope();
            var user = await own.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByEmailAsync(Email);
            return await own.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>().CreateUserPrincipalAsync(user!);
        }

        using var scope = _app.Services.CreateScope();
        var provider = (StampAuthenticationStateProvider)scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>();
        var before = await SignedInAsync();
        await ResetAsync(Client(_app), await RequestLinkAsync(_app));
        // A reconnect: the same account, with the old stamp or with one from a new sign-in.
        var replacement = signedInAgain ? await SignedInAsync() : before;
        provider.SetAuthenticationState(Task.FromResult(new AuthenticationState(replacement)));

        // The base class signs the page out on false, also for a check whose state was replaced meanwhile.
        Assert.Equal(signedInAgain, await ValidAsync(provider, before, new CancellationToken(canceled: true)));

        Assert.False(await ValidAsync(provider, before));
    }

    [Fact]
    public async Task An_open_page_asks_the_database_only_after_a_reset()
    {
        var logs = new Logs();
        using var app = Start(builder => builder.ConfigureLogging(logging => logging.AddProvider(logs)));
        var user = await CreateAsync(app);
        using var scope = app.Services.CreateScope();
        var principal = await scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>().CreateUserPrincipalAsync(user);
        var clock = new ShiftedClock();
        var resets = new PasswordResets(clock);
        StampAuthenticationStateProvider Page() => new(app.Services.GetRequiredService<ILoggerFactory>(),
            app.Services.GetRequiredService<IServiceScopeFactory>(), resets);
        async Task<int> QueriesAsync(StampAuthenticationStateProvider page, bool valid)
        {
            clock.Shift += TimeSpan.FromSeconds(1);
            logs.Lines.Clear();
            Assert.Equal(valid, await ValidAsync(page, principal));
            return logs.Lines.Count(line => line.Contains("Executed DbCommand"));
        }

        var open = Page();
        Assert.Equal(0, await QueriesAsync(open, valid: true));
        resets.Happened();
        // A page loaded just after a reset may have come with a cookie that was not checked yet.
        var fresh = Page();
        Assert.True(await QueriesAsync(open, valid: true) > 0);
        Assert.True(await QueriesAsync(fresh, valid: true) > 0);
        Assert.Equal(0, await QueriesAsync(open, valid: true));
        clock.Shift += 3 * StampAuthenticationStateProvider.Interval;
        Assert.Equal(0, await QueriesAsync(Page(), valid: true));

        await UsersAsync(app, async users => await users.UpdateSecurityStampAsync((await users.FindByIdAsync(user.Id))!));
        resets.Happened();
        Assert.True(await QueriesAsync(open, valid: false) > 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_a_refused_letter_gives_its_place_back(bool refused)
    {
        var mailer = new FailsOnce(refused
            ? new HttpRequestException("refused", null, HttpStatusCode.BadRequest)
            : new TaskCanceledException("timeout"));
        using var app = Start(builder => builder.ConfigureTestServices(services => services.AddSingleton<IMailer>(mailer)));
        await CreateAsync(app);
        await CreateAsync(app, "last@example.com");

        await ForgotAsync(Client(app));
        await ForgotAsync(Client(app));
        await ForgotAsync(Client(app), "last@example.com");
        for (var attempt = 0; attempt < 200 && !mailer.Sent.Contains("last@example.com"); attempt++)
        {
            await Task.Delay(25);
        }

        Assert.Equal(refused ? [Email, "last@example.com"] : ["last@example.com"], mailer.Sent);
    }

    [Theory]
    [InlineData("/account/forgot-password", "/forgot-password?error=limit")]
    [InlineData("/account/reset-password", "/reset-password?error=limit")]
    [InlineData("/account/Reset-Password/", "/reset-password?error=limit")]
    public async Task The_rate_limit_answers_on_the_forms_own_page(string url, string expected)
    {
        using var app = Start(builder => builder.UseSetting("RateLimits:AuthPerMinute", "1"));
        var client = Client(app);
        await ForgotAsync(client);

        var limited = await PostAsync(client, url, ("email", Email), ("id", "a"), ("code", "secret-code"), ("password", NewPassword));

        Assert.Equal(expected, limited.Headers.Location!.OriginalString);
        // The reset page is under the same limit, so it answers 429 with the same words.
        var page = WebUtility.HtmlDecode(await (await client.GetAsync(expected)).Content.ReadAsStringAsync());
        Assert.Contains("Забагато спроб. Спробуй за хвилину.", page);
        Assert.DoesNotContain("Посилання не діє", page);
        Assert.Equal(expected.StartsWith("/reset"), page.Contains("відкрий посилання з листа ще раз"));
    }

    [Fact]
    public async Task An_account_without_a_password_gets_one()
    {
        await CreateAsync(_app, password: null);

        await ResetAsync(Client(_app), await RequestLinkAsync(_app), NewPassword);

        Assert.Equal("/", (await SignInAsync(Client(_app), NewPassword)).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task The_identity_api_sends_no_letters()
    {
        var user = await CreateAsync(_app);
        await UsersAsync(_app, async users =>
        {
            var stored = (await users.FindByIdAsync(user.Id))!;
            stored.EmailConfirmed = true;
            return await users.UpdateAsync(stored);
        });
        var client = _app.CreateClient();

        await client.PostAsJsonAsync("/api/auth/register", new { email = "api@example.com", password = Password });
        await client.PostAsJsonAsync("/api/auth/resendConfirmationEmail", new { email = Email });

        await CreateAsync(_app, "last@example.com");
        await RequestLinkAsync(_app, "last@example.com");
        Assert.Single(_app.Services.GetRequiredService<StubMailer>().Letters);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public async Task The_identity_api_cannot_restore_a_password(string featureOn)
    {
        using var app = Start(builder => builder.UseSetting("Email:UseStub", featureOn));
        var user = await CreateAsync(app);
        // What the code of a letter is, for an account the Identity route would accept.
        var code = await UsersAsync(app, async users =>
        {
            var stored = (await users.FindByIdAsync(user.Id))!;
            stored.EmailConfirmed = true;
            await users.UpdateAsync(stored);
            return Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(
                System.Text.Encoding.UTF8.GetBytes(await users.GeneratePasswordResetTokenAsync(stored)));
        });
        var client = app.CreateClient();

        foreach (var url in new[] { "/api/auth/resetPassword", "/api/auth/ResetPassword/" })
        {
            var response = await client.PostAsJsonAsync(url, new { email = Email, resetCode = code, newPassword = NewPassword });
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/auth/forgotPassword", new { email = Email })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/auth/resetPassword", new StringContent("{", System.Text.Encoding.UTF8, "application/json"))).StatusCode);
        Assert.Equal("/", (await SignInAsync(Client(app), Password)).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task An_ordinary_person_stays_well_within_the_limit()
    {
        using var app = Start(builder => builder.UseSetting("RateLimits:AuthPerMinute", "20"));
        await CreateAsync(app);
        var link = await RequestLinkAsync(app);
        var client = Client(app);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(ResetUrl(link))).StatusCode);
        var failed = await ResetAsync(client, link, "short");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(failed.Headers.Location)).StatusCode);
        Assert.Equal("/login?reset=done", (await ResetAsync(client, link)).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Opening_a_link_is_limited_and_a_limited_visit_asks_nothing()
    {
        var logs = new Logs();
        using var app = Start(builder =>
        {
            builder.UseSetting("RateLimits:AuthPerMinute", "2");
            builder.ConfigureLogging(logging => logging.AddProvider(logs));
        });
        var user = await CreateAsync(app);
        var url = ResetUrl((user.Id, "YWJj"));
        var client = Client(app);
        int Queries() => logs.Lines.Count(line => line.Contains("Executed DbCommand"));

        logs.Lines.Clear();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        Assert.True(Queries() > 0);
        await client.GetAsync(url);

        logs.Lines.Clear();
        var limited = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("no-referrer", limited.Headers.GetValues("Referrer-Policy").Single());
        Assert.True(limited.Headers.CacheControl!.NoStore);
        var page = WebUtility.HtmlDecode(await limited.Content.ReadAsStringAsync());
        Assert.Contains("Забагато спроб. Спробуй за хвилину.", page);
        Assert.DoesNotContain("YWJj", page);
        Assert.Equal(0, Queries());
    }

    [Fact]
    public async Task A_link_without_a_readable_id_and_code_asks_the_database_nothing()
    {
        var logs = new Logs();
        using var app = Start(builder => builder.ConfigureLogging(logging => logging.AddProvider(logs)));
        var client = Client(app);
        await client.GetAsync("/login");
        logs.Lines.Clear();

        foreach (var query in new[] { "", "?id=a", "?code=YWJj", "?id=a&code=%25%25%25" })
        {
            Assert.Contains(InvalidLink, await PageAsync(client, "/reset-password" + query));
        }

        Assert.DoesNotContain(logs.Lines, line => line.Contains("Executed DbCommand"));
    }

    [Fact]
    public async Task Without_a_mail_service_the_feature_is_off()
    {
        using var app = Start(builder => builder.UseSetting("Email:UseStub", "false"));
        var client = Client(app);

        Assert.DoesNotContain("/forgot-password", await PageAsync(client, "/login"));
        var help = await PageAsync(client, "/help");
        Assert.Contains("Відновити забутий пароль поки що не можна.", help);
        Assert.DoesNotContain("/forgot-password", help);
        foreach (var url in new[] { "/forgot-password", "/reset-password?id=a&code=b", "/dev/letters?to=a" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        }

        // Nothing is mapped for the posts.
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await ForgotAsync(client)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await ResetAsync(client, ("a", "b"))).StatusCode);
    }

    [Fact]
    public async Task With_a_mail_service_the_login_and_the_help_lead_to_it()
    {
        var client = Client(_app);

        Assert.Contains("href=\"/forgot-password\"", await PageAsync(client, "/login"));
        var help = await PageAsync(client, "/help");
        Assert.Contains("href=\"/forgot-password\"", help);
        Assert.DoesNotContain("поки що не можна", help);
        Assert.Contains("action=\"/account/forgot-password\"", await PageAsync(client, "/forgot-password"));
    }

    [Theory]
    [InlineData("Production", "true", "", "", "https://cook.example", false)]
    [InlineData("Production", "false", "key", "a@cook.example", "https://cook.example", true)]
    [InlineData("Production", "false", "key", "a@cook.example", "", false)]
    [InlineData("Production", "false", "key", "a@cook.example", "http://cook.example", false)]
    [InlineData("Production", "false", "key", "", "https://cook.example", false)]
    [InlineData("Production", "false", "", "a@cook.example", "https://cook.example", false)]
    [InlineData("Development", "false", "key", "a@cook.example", "", true)]
    public void The_feature_needs_a_key_a_sender_and_a_public_address(
        string environment, string stub, string key, string from, string publicUrl, bool enabled)
    {
        using var app = Start(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("Email:UseStub", stub);
            builder.UseSetting("Email:BrevoApiKey", key);
            builder.UseSetting("Email:From", from);
            builder.UseSetting("SilpoMcp:PublicUrl", publicUrl);
        });

        Assert.Equal(enabled, app.Services.GetRequiredService<PasswordResetSettings>().Enabled);
        Assert.Null(app.Services.GetService<StubMailer>());
    }

    [Fact]
    public void The_limits_are_per_account_and_per_day()
    {
        var clock = new ShiftedClock();
        var limiter = new LetterLimiter(clock);

        Assert.True(limiter.TryTake("a"));
        clock.Shift = TimeSpan.FromMinutes(4);
        Assert.False(limiter.TryTake("a"));
        Assert.True(limiter.TryTake("b"));
        for (var letter = 1; letter < 5; letter++)
        {
            clock.Shift = TimeSpan.FromMinutes(6 * letter);
            Assert.True(limiter.TryTake("a"));
        }

        clock.Shift = TimeSpan.FromHours(2);
        Assert.False(limiter.TryTake("a"));
        for (var account = 0; account < 244; account++)
        {
            Assert.True(limiter.TryTake($"other-{account}"));
        }

        Assert.False(limiter.TryTake("one-too-many"));
        clock.Shift = TimeSpan.FromHours(27);
        Assert.True(limiter.TryTake("a"));
    }

    [Fact]
    public async Task Brevo_gets_the_letter_in_its_own_format()
    {
        var handler = new FakeBrevo(HttpStatusCode.Created);

        await new BrevoMailer(new HttpClient(handler), "test-key", "from@cook.example")
            .SendAsync(new Letter(Email, "Subject", "Text", "<p>Html</p>"), CancellationToken.None);

        Assert.Equal(HttpMethod.Post, handler.Request!.Method);
        Assert.Equal("https://api.brevo.com/v3/smtp/email", handler.Request.RequestUri!.ToString());
        Assert.Equal("test-key", handler.Request.Headers.GetValues("api-key").Single());
        Assert.Equal("""
            {"sender":{"name":"BuyAndCook","email":"from@cook.example"},"to":[{"email":"cook@example.com"}],"subject":"Subject","textContent":"Text","htmlContent":"\u003Cp\u003EHtml\u003C/p\u003E"}
            """, handler.Body);
        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => new BrevoMailer(new HttpClient(new FakeBrevo(HttpStatusCode.BadRequest)), "test-key", "from@cook.example")
            .SendAsync(new Letter(Email, "Subject", "Text", "Html"), CancellationToken.None));
        Assert.DoesNotContain(Email, refused.Message);
    }

    [Fact]
    public async Task The_logs_hold_no_address_link_token_or_key()
    {
        var logs = new Logs();
        using var app = Start(builder =>
        {
            builder.UseSetting("Email:UseStub", "false");
            builder.UseSetting("Email:BrevoApiKey", "secret-key");
            builder.UseSetting("Email:From", "from@cook.example");
            builder.ConfigureTestServices(services => services.AddSingleton<IMailer, BrokenMailer>());
            builder.ConfigureLogging(logging => logging.AddProvider(logs));
        });
        var user = await CreateAsync(app);
        var code = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(System.Text.Encoding.UTF8.GetBytes(
            await UsersAsync(app, async users => await users.GeneratePasswordResetTokenAsync((await users.FindByIdAsync(user.Id))!))));
        var client = Client(app);

        await ForgotAsync(client);
        for (var attempt = 0; attempt < 200 && !logs.Lines.Any(line => line.Contains("letter was not sent")); attempt++)
        {
            await Task.Delay(25);
        }

        await client.GetAsync(ResetUrl((user.Id, code)));
        await ResetAsync(client, (user.Id, code), "short");
        await ResetAsync(client, (user.Id, code));

        Assert.Contains(logs.Lines, line => line.Contains("letter was not sent"));
        foreach (var secret in new[] { Email, "secret-key", code, "reset-password?", NewPassword })
        {
            Assert.DoesNotContain(logs.Lines, line => line.Contains(secret));
        }
    }

    private sealed class FailsOnce(Exception failure) : IMailer
    {
        private Exception? _failure = failure;

        public ConcurrentQueue<string> Sent { get; } = new();

        public Task SendAsync(Letter letter, CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _failure, null) is { } exception)
            {
                return Task.FromException(exception);
            }

            Sent.Enqueue(letter.To);
            return Task.CompletedTask;
        }
    }

    private sealed class BrokenMailer : IMailer
    {
        public Task SendAsync(Letter letter, CancellationToken cancellationToken) =>
            throw new HttpRequestException($"refused {letter.To} {letter.Text}");
    }

    private sealed class HangingMailer : IMailer
    {
        public Task SendAsync(Letter letter, CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);
    }

    private sealed class ShiftedClock : TimeProvider
    {
        public TimeSpan Shift { get; set; }

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Shift;
    }

    private sealed class FakeBrevo(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status);
        }
    }

    private sealed class Logs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose() { }
    }
}
