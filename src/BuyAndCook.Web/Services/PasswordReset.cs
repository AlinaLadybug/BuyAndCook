using System.Net;
using System.Text;
using System.Threading.Channels;
using BuyAndCook.Web.Components.Pages;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace BuyAndCook.Web.Services;

/// <summary>Whether a forgotten password can be restored, and the only address the letters may link to.</summary>
public sealed record PasswordResetSettings(bool Enabled, string PublicUrl);

public sealed class PasswordResetTokenProviderOptions : DataProtectionTokenProviderOptions
{
    public PasswordResetTokenProviderOptions()
    {
        Name = PasswordReset.TokenProvider;
        TokenLifespan = TimeSpan.FromHours(1);
    }
}

/// <summary>A provider of its own, so that the one hour applies only to the tokens of password reset and email change.</summary>
public sealed class PasswordResetTokenProvider(IDataProtectionProvider protection,
    IOptions<PasswordResetTokenProviderOptions> options, ILogger<DataProtectorTokenProvider<IdentityUser>> logger)
    : DataProtectorTokenProvider<IdentityUser>(protection, options, logger);

/// <summary>
/// When a password was last reset, so that open pages ask the database only after one. In memory: the app runs as
/// one instance.
/// </summary>
public sealed class PasswordResets(TimeProvider time)
{
    private long _last;

    public DateTimeOffset Now => time.GetUtcNow();

    public DateTimeOffset Last => new(Interlocked.Read(ref _last), TimeSpan.Zero);

    public void Happened() => Interlocked.Exchange(ref _last, Now.UtcTicks);
}

/// <summary>
/// Addresses waiting for a letter. The request only puts the address here, so that its answer and its time are the
/// same whether or not there is such an account. A full queue drops the request. With a change the letter belongs to
/// an email change, otherwise to a forgotten password.
/// </summary>
public sealed class PasswordResetQueue
{
    private readonly Channel<(string Address, EmailChangeLetter? Change)> _addresses =
        Channel.CreateBounded<(string, EmailChangeLetter?)>(100);

    public ChannelReader<(string Address, EmailChangeLetter? Change)> Addresses => _addresses.Reader;

    public bool TryAdd(string address, EmailChangeLetter? change = null) => _addresses.Writer.TryWrite((address, change));
}

/// <summary>
/// At most one letter per account in 5 minutes, 5 per account and 250 in total in 24 hours (Brevo's free plan
/// allows 300 a day). In memory: the app runs as one instance, and a restart starts the counts again.
/// </summary>
public sealed class LetterLimiter(TimeProvider time)
{
    private const int PerAccountPerDay = 5;
    private const int PerDay = 250;
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(5);
    private readonly List<(string Account, DateTimeOffset At)> _sent = [];

    public bool TryTake(string account)
    {
        lock (_sent)
        {
            var now = time.GetUtcNow();
            _sent.RemoveAll(letter => now - letter.At >= TimeSpan.FromDays(1));
            var own = _sent.Where(letter => letter.Account == account).ToList();
            if (_sent.Count >= PerDay || own.Count >= PerAccountPerDay || own.Any(letter => now - letter.At < Pause))
            {
                return false;
            }

            _sent.Add((account, now));
            return true;
        }
    }

    /// <summary>A place in the day's total only: a notice that no pause or account limit may hold back.</summary>
    public bool TryTakeNotice()
    {
        lock (_sent)
        {
            var now = time.GetUtcNow();
            _sent.RemoveAll(letter => now - letter.At >= TimeSpan.FromDays(1));
            if (_sent.Count >= PerDay)
            {
                return false;
            }

            _sent.Add(("", now));
            return true;
        }
    }

    /// <summary>Frees the place of the account's last letter: it was refused and never left.</summary>
    public void GiveBack(string account)
    {
        lock (_sent)
        {
            if (_sent.FindLastIndex(letter => letter.Account == account) is var last and >= 0)
            {
                _sent.RemoveAt(last);
            }
        }
    }
}

/// <summary>Sends the queued letters, one at a time, after the request has been answered.</summary>
public sealed class PasswordResetSender(PasswordResetQueue queue, LetterLimiter limiter, PasswordResetSettings settings,
    IMailer mailer, IServiceScopeFactory scopes, IServer server, TimeProvider time, ILogger<PasswordResetSender> logger) : BackgroundService
{
    // Email change letters per recipient, so that many accounts cannot flood one mailbox.
    private readonly LetterLimiter _recipients = new(time);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var (address, change) in queue.Addresses.ReadAllAsync(stoppingToken))
        {
            try
            {
                await (change == null ? SendAsync(address, stoppingToken) : SendChangeAsync(address, change, stoppingToken));
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // Not the exception itself: its text is not under our control and may hold the address.
                logger.LogError("A {Kind} letter was not sent: {Error} {Status}",
                    change == null ? "password reset" : "email change", exception.GetType().Name, (exception as HttpRequestException)?.StatusCode);
            }
        }
    }

    private async Task SendAsync(string address, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        if (await users.FindByEmailAsync(address) is not { Email: { } email } user)
        {
            return;
        }

        if (!limiter.TryTake(user.Id))
        {
            logger.LogWarning("A password reset letter was not sent: the limit is reached.");
            return;
        }

        var code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(await users.GeneratePasswordResetTokenAsync(user)));
        var link = QueryHelpers.AddQueryString($"{BaseUrl()}/reset-password",
            new Dictionary<string, string?> { ["id"] = user.Id, ["code"] = code });
        try
        {
            await mailer.SendAsync(Write(email, "Новий пароль для BuyAndCook", "Щоб задати новий пароль для BuyAndCook",
                "Задати новий пароль для BuyAndCook", link, "Посилання діє 1 годину й спрацює один раз.",
                "пароль не зміниться"), cancellationToken);
        }
        catch (HttpRequestException exception) when (exception.StatusCode != null)
        {
            // An answer that refuses it. After a timeout the letter may still go out, so the place stays taken.
            limiter.GiveBack(user.Id);
            throw;
        }
    }

    // The request has taken the limiter's place and made the code without looking at the new address: only here is it
    // looked up. Free or taken, one letter goes to it, and no place is given back: neither tells which it was.
    private async Task SendChangeAsync(string address, EmailChangeLetter change, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        if (change.Code is not { } code)
        {
            // Limited per recipient as well: anyone can register a stranger's address and move away from it.
            if (!_recipients.TryTake($"notice:{users.NormalizeEmail(address)}") || !limiter.TryTakeNotice())
            {
                logger.LogWarning("An email change notice was not sent: the limit is reached.");
                return;
            }

            await mailer.SendAsync(Plain(address, "Email акаунта BuyAndCook змінено",
                "Email твого акаунта в BuyAndCook змінено: ця адреса для входу більше не працює.",
                $"Якщо це не ти, напиши на {HelpPage.SupportEmail}."), cancellationToken);
            return;
        }

        if (!_recipients.TryTake(users.NormalizeEmail(address)))
        {
            return;
        }

        var byEmail = await users.FindByEmailAsync(address);
        var byName = await users.FindByNameAsync(address);
        if (byEmail != null || byName != null)
        {
            await mailer.SendAsync(Plain(address, "Спроба вказати твій email у BuyAndCook",
                "Хтось спробував вказати цю адресу для іншого акаунта BuyAndCook.",
                "Нічого не змінилося, тобі нічого не треба робити."), cancellationToken);
            return;
        }

        var link = $"{BaseUrl()}/confirm-email?code={code}";
        await mailer.SendAsync(Write(address, "Новий email для BuyAndCook", "Щоб зробити цю адресу своїм email у BuyAndCook",
            "Підтвердити новий email для BuyAndCook", link,
            "Посилання діє 1 годину й спрацює один раз. Відкрий його й натисни «Змінити email». Якщо сторінка попросить увійти, увійди зі старим email.",
            "нічого не зміниться"), cancellationToken);
    }

    private static Letter Plain(string to, string subject, string first, string second) => new(to, subject,
        $"""
        Привіт!

        {first}

        {second}
        """,
        $"""
        <!DOCTYPE html>
        <html lang="uk">
        <body>
        <p>Привіт!</p>
        <p>{first}</p>
        <p>{second}</p>
        </body>
        </html>
        """);

    // Never from the request: a forged Host header would send the token to someone else's site.
    private string BaseUrl() => settings.PublicUrl != ""
        ? settings.PublicUrl
        // Development only (the feature is off elsewhere without a public address): where the app listens.
        : server.Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault()?.TrimEnd('/') ?? "http://localhost:5165";

    private static Letter Write(string to, string subject, string purpose, string action, string link, string life, string unchanged)
    {
        var href = WebUtility.HtmlEncode(link);
        return new Letter(to, subject,
            $"""
            Привіт!

            {purpose}, відкрий посилання:
            {link}

            {life}

            Якщо це не ти, просто проігноруй листа: {unchanged}.
            """,
            $"""
            <!DOCTYPE html>
            <html lang="uk">
            <body>
            <p>Привіт!</p>
            <p><a href="{href}">{action}</a></p>
            <p>{life}</p>
            <p>Якщо це не ти, просто проігноруй листа: {unchanged}.</p>
            </body>
            </html>
            """);
    }
}

public static class PasswordReset
{
    public const string TokenProvider = "PasswordReset";

    /// <summary>
    /// On with a Brevo key, a sender and a public https address. In Development the address may be missing, and
    /// Email:UseStub turns on an in-memory mailer instead of Brevo.
    /// </summary>
    public static void AddPasswordReset(this IdentityBuilder identity, WebApplicationBuilder builder, string publicUrl)
    {
        var development = builder.Environment.IsDevelopment();
        var stub = development && builder.Configuration.GetValue<bool>("Email:UseStub");
        var key = builder.Configuration["Email:BrevoApiKey"];
        var from = builder.Configuration["Email:From"];
        publicUrl = publicUrl.TrimEnd('/');
        var reachable = development || (Uri.TryCreate(publicUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps);
        var configured = !string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(from) && reachable;

        builder.Services.AddSingleton(new PasswordResetSettings(stub || configured, publicUrl));
        builder.Services.AddSingleton(new PasswordResets(TimeProvider.System));
        identity.AddTokenProvider<PasswordResetTokenProvider>(TokenProvider);
        builder.Services.Configure<IdentityOptions>(options =>
        {
            options.Tokens.PasswordResetTokenProvider = TokenProvider;
            options.Tokens.ChangeEmailTokenProvider = TokenProvider;
        });
        if (!stub && !configured)
        {
            return;
        }

        if (stub)
        {
            builder.Services.AddSingleton<StubMailer>();
            builder.Services.AddSingleton<IMailer>(sp => sp.GetRequiredService<StubMailer>());
        }
        else
        {
            builder.Services.AddSingleton<IMailer>(new BrevoMailer(new HttpClient { Timeout = TimeSpan.FromSeconds(15) }, key!, from!));
        }

        builder.Services.AddSingleton<PasswordResetQueue>();
        builder.Services.AddSingleton(new LetterLimiter(TimeProvider.System));
        builder.Services.AddHostedService<PasswordResetSender>();
    }
}
