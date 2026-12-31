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
    public async Task A_taken_address_is_answered_like_a_free_one_and_its_owner_is_told()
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
        Assert.Equal(["taken@example.com", New], await SentToAsync());
        var told = await LetterAsync(_app, "taken@example.com");
        Assert.Contains("Нічого не змінилося", told.Text);
        Assert.DoesNotContain("confirm-email", told.Text + told.Html);
        Assert.DoesNotContain(Old, told.Text + told.Html);
    }

    [Fact]
    public async Task One_mailbox_is_not_flooded_by_many_accounts()
    {
        foreach (var from in new[] { Old, "second@example.com" })
        {
            await CreateAsync(_app, from);
            Assert.Equal("/profile?sent=1", To(await ChangeAsync(await SignedInAsync(_app, from), from == Old ? New : New.ToUpperInvariant())));
        }

        Assert.Equal([New], await SentToAsync());
    }

    [Fact]
    public async Task The_old_address_is_told_of_the_change_without_the_new_one()
    {
        await CreateAsync(_app);
        var client = await SignedInAsync(_app);
        var code = await RequestAsync(_app, client);

        // Within the five minutes of the letter just asked for.
        Assert.Equal("/profile?changed=1", To(await ConfirmAsync(client, code)));

        var notice = await LetterAsync(_app, Old);
        Assert.Contains("змінено", notice.Text);
        Assert.Contains("olegolegovich1996@gmail.com", notice.Text);
        Assert.Contains("olegolegovich1996@gmail.com", notice.Html);
        Assert.DoesNotContain(New, notice.Text + notice.Html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_notice_stays_within_the_day_total()
    {
        await CreateAsync(_app);
        var client = await SignedInAsync(_app);
        var limiter = _app.Services.GetRequiredService<LetterLimiter>();
        for (var taken = 0; taken < 249; taken++)
        {
            Assert.True(limiter.TryTake($"account-{taken}"));
        }

        var code = await RequestAsync(_app, client);
        Assert.Equal("/profile?changed=1", To(await ConfirmAsync(client, code)));

        await Task.Delay(500);
        Assert.DoesNotContain(_app.Services.GetRequiredService<StubMailer>().Letters, letter => letter.To == Old);
    }

    [Fact]
    public async Task One_address_is_not_flooded_with_notices()
    {
        // Anyone can register the address again after moving away from it.
        foreach (var next in new[] { "first@example.com", "second@example.com" })
        {
            await CreateAsync(_app);
            var client = await SignedInAsync(_app);
            var code = await RequestAsync(_app, client, next);
            Assert.Equal("/profile?changed=1", To(await ConfirmAsync(client, code)));
        }

        await Task.Delay(500);
        Assert.Single(_app.Services.GetRequiredService<StubMailer>().Letters, letter => letter.To == Old);
    }

    [Fact]
    public async Task A_notice_that_cannot_be_sent_does_not_stop_the_change()
    {
        var logs = new Logs();
        var mailer = new RefusingMailer(Old);
        using var app = Start(builder => builder
            .ConfigureLogging(logging => logging.AddProvider(logs))
            .ConfigureTestServices(services => services.AddSingleton<IMailer>(mailer)));
        var user = await CreateAsync(app);
        var client = await SignedInAsync(app);
        await ChangeAsync(client);
        var code = Code(await mailer.SentAsync());

        Assert.Equal("/profile?changed=1", To(await ConfirmAsync(client, code)));

        Assert.Equal((New, New), await StoredAsync(app, user.Id));
        await WaitForAsync(logs, "letter was not sent");
        Assert.DoesNotContain(logs.Lines, line => line.Contains(Old) || line.Contains(New));
    }

    private static async Task WaitForAsync(Logs logs, string text)
    {
        for (var attempt = 0; attempt < 200 && !logs.Lines.Any(line => line.Contains(text)); attempt++)
        {
            await Task.Delay(25);
        }

        Assert.Contains(logs.Lines, line => line.Contains(text));
    }

    // The account of a Google or Facebook sign-in with a second factor key and an open session: no password.
    private async Task<HttpClient> ProviderSessionAsync(bool confirmed)
    {
        await CreateAsync(_app);
        await UsersAsync(_app, async users => await users.ResetAuthenticatorKeyAsync((await users.FindByEmailAsync(Old))!));
        var client = await SignedInAsync(_app);
        await UsersAsync(_app, async users =>
        {
            var user = (await users.FindByEmailAsync(Old))!;
            // Behind the back of the cookie: the stamp stays, so the session does.
            user.PasswordHash = null;
            user.EmailConfirmed = confirmed;
            return await users.AddLoginAsync(user, new UserLoginInfo("Google", "g-1", "Google"));
        });
        return client;
    }

    private static Task<(bool Marked, bool Key)> TokensAsync(WebApplicationFactory<Program> app) => UsersAsync(app, async users =>
    {
        var user = (await users.FindByEmailAsync(Old))!;
        return (await EmailChange.PasswordUnprovenAsync(users, user), await users.GetAuthenticatorKeyAsync(user) != null);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_password_added_by_a_session_cannot_move_the_account_until_a_letter_proves_one(bool confirmed)
    {
        var session = await ProviderSessionAsync(confirmed);
        Assert.Equal("/set-password?done=1", To(await PostAsync(session, "/account/set-password", ("password", Password))));

        var page = await PageAsync(session, "/profile");
        Assert.Contains("спочатку задай новий пароль через листа", page);
        Assert.Contains("href=\"/forgot-password\"", page);
        Assert.DoesNotContain("action=\"/account/change-email\"", page);
        Assert.Equal("/profile", To(await ChangeAsync(session)));
        Assert.Empty(await SentToAsync());

        // The owner of the mailbox sets a password through the letter.
        await PostAsync(Client(_app), "/account/forgot-password", ("email", Old));
        var letter = await LetterAsync(_app, Old);
        var link = Regex.Match(letter.Text, @"/reset-password\?id=([^&\s]+)&code=(\S+)");
        var fields = new[] { ("id", link.Groups[1].Value), ("code", link.Groups[2].Value) };
        await PostAsync(Client(_app), "/account/reset-password", [.. fields, ("password", "short")]);
        Assert.True((await TokensAsync(_app)).Marked);
        Assert.StartsWith("/login?reset=", To(await PostAsync(Client(_app), "/account/reset-password", [.. fields, ("password", Password)])));

        // Only the mark goes from a proven account; a first proof removes the second factor too.
        Assert.Equal((false, confirmed), await TokensAsync(_app));
        // The reset letter does not hold back the change: they are counted apart.
        Assert.Equal("/profile?sent=1", To(await ChangeAsync(await SignedInAsync(_app))));
        using var later = Start();
        var client = await SignedInAsync(later);
        Assert.Contains("action=\"/account/change-email\"", await PageAsync(client, "/profile"));
        Assert.Equal("/profile?sent=1", To(await ChangeAsync(client)));
    }

    [Fact]
    public async Task A_provider_that_is_not_linked_is_named_before_a_change()
    {
        using var app = Start(builder => builder
            .UseSetting("Authentication:Facebook:AppId", "id")
            .UseSetting("Authentication:Facebook:AppSecret", "secret"));
        await CreateAsync(app);

        // Google may be configured on this machine too, so only the end of the list is looked for.
        Assert.Contains($"Facebook з адресою {Old}? Спочатку увійди так ще раз", await PageAsync(await SignedInAsync(app), "/profile"));
    }

    [Theory]
    [InlineData("cook@gmail.com", true)]
    [InlineData("cook@googlemail.com", true)]
    [InlineData("cook@example.com", false)]
    public async Task The_first_reset_keeps_a_Google_link_to_a_gmail_address_only(string email, bool kept)
    {
        var user = await CreateAsync(_app, email);
        await UsersAsync(_app, async users => await users.AddLoginAsync(
            (await users.FindByIdAsync(user.Id))!, new UserLoginInfo("Google", "g-1", "Google")));

        await PostAsync(Client(_app), "/account/forgot-password", ("email", email));
        var link = Regex.Match((await LetterAsync(_app, email)).Text, @"/reset-password\?id=([^&\s]+)&code=(\S+)");
        await PostAsync(Client(_app), "/account/reset-password",
            ("id", link.Groups[1].Value), ("code", link.Groups[2].Value), ("password", "Another-password-2"));

        // Without it, Google would open a new empty account after an email change.
        Assert.Equal(kept ? 1 : 0, await UsersAsync(_app, async users =>
            (await users.GetLoginsAsync((await users.FindByIdAsync(user.Id))!)).Count));
    }

    [Fact]
    public async Task A_marked_account_cannot_confirm_either()
    {
        var user = await CreateAsync(_app);
        var client = await SignedInAsync(_app);
        var code = await RequestAsync(_app, client);
        await UsersAsync(_app, async users => await users.SetAuthenticationTokenAsync(
            (await users.FindByIdAsync(user.Id))!, EmailChange.MarkProvider, EmailChange.MarkName, "1"));

        Assert.Equal("/profile", To(await ConfirmAsync(client, code)));
        Assert.Equal((Old, Old), await StoredAsync(_app, user.Id));
    }

    [Fact]
    public async Task An_account_that_has_a_password_is_never_marked()
    {
        await CreateAsync(_app);

        await PostAsync(await SignedInAsync(_app), "/account/set-password", ("password", "Another-password-2"));

        Assert.False((await TokensAsync(_app)).Marked);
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
    public async Task A_refused_letter_keeps_its_place()
    {
        var logs = new Logs();
        using var app = Start(builder => builder
            .ConfigureLogging(logging => logging.AddProvider(logs))
            .ConfigureTestServices(services => services.AddSingleton<IMailer>(new RefusingMailer(New))));
        await CreateAsync(app);
        var client = await SignedInAsync(app);

        Assert.Equal("/profile?sent=1", To(await ChangeAsync(client)));
        await WaitForAsync(logs, "letter was not sent");
        await Task.Delay(100);
        Assert.Equal("/profile?error=wait", To(await ChangeAsync(client)));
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
        Assert.Equal(HttpStatusCode.OK, (await api.PostAsJsonAsync("/api/auth/manage/info", new { newEmail = New })).StatusCode);
        // And the code of our own letter is sealed: it is no token to this route.
        var code = await RequestAsync(_app, await SignedInAsync(_app));
        var confirmed = await _app.CreateClient().GetAsync(
            $"/api/auth/confirmEmail?userId={user.Id}&code={code}&changedEmail={Uri.EscapeDataString(New)}");
        Assert.Equal(HttpStatusCode.Unauthorized, confirmed.StatusCode);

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

    // Refuses the letters to one address and keeps the others.
    private sealed class RefusingMailer(string refused) : IMailer
    {
        private readonly TaskCompletionSource<Letter> _sent = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<Letter> SentAsync() => _sent.Task.WaitAsync(TimeSpan.FromSeconds(10));

        public Task SendAsync(Letter letter, CancellationToken cancellationToken)
        {
            if (letter.To == refused)
            {
                throw new HttpRequestException("refused", null, HttpStatusCode.BadRequest);
            }

            _sent.TrySetResult(letter);
            return Task.CompletedTask;
        }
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
