using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;

namespace BuyAndCook.Web.Silpo;

public static class SilpoSignInEndpoints
{
    private const string AttemptCookie = "silpo-sign-in";
    private const string CallbackPath = "/silpo/callback";

    public static void MapSilpoSignIn(this WebApplication app, bool useStub)
    {
        var protector = app.Services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("BuyAndCook.Silpo.SignIn.v1").ToTimeLimitedDataProtector();

        app.MapGet("/silpo/connect", async (HttpContext context, SilpoOAuth oauth, SilpoMcpSettings settings, ILoggerFactory loggers) =>
        {
            if (useStub)
            {
                await SignInAsync(context, UserId(context.User) ?? NewUserId());
                return Results.Redirect("/silpo");
            }

            var origin = settings.PublicUrl == "" ? $"{context.Request.Scheme}://{context.Request.Host}" : settings.PublicUrl.TrimEnd('/');
            try
            {
                var (url, attempt) = await oauth.StartAsync(origin + CallbackPath, context.RequestAborted);
                context.Response.Cookies.Append(
                    AttemptCookie,
                    protector.Protect(JsonSerializer.Serialize(attempt), TimeSpan.FromMinutes(15)),
                    AttemptCookieOptions(context));
                return Results.Redirect(url);
            }
            catch (HttpRequestException ex)
            {
                loggers.CreateLogger("Silpo").LogWarning("Silpo sign-in could not start: {Status}", ex.StatusCode);
                return Results.Redirect("/silpo?error=unavailable");
            }
        });

        app.MapGet(CallbackPath, async (HttpContext context, SilpoOAuth oauth, ILoggerFactory loggers, string? code, string? state, string? iss) =>
        {
            var cookie = context.Request.Cookies[AttemptCookie];
            context.Response.Cookies.Delete(AttemptCookie, AttemptCookieOptions(context));
            if (cookie == null)
            {
                return Results.Redirect("/silpo?error=failed");
            }

            try
            {
                var attempt = JsonSerializer.Deserialize<SilpoSignInAttempt>(protector.Unprotect(cookie))!;
                var userId = UserId(context.User) ?? NewUserId();
                if (!await oauth.CompleteAsync(userId, attempt, code, state, iss, context.RequestAborted))
                {
                    return Results.Redirect("/silpo?error=failed");
                }

                await SignInAsync(context, userId);
                return Results.Redirect("/silpo");
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                return Results.Redirect("/silpo?error=failed");
            }
            catch (HttpRequestException ex)
            {
                loggers.CreateLogger("Silpo").LogWarning("Silpo sign-in could not finish: {Status}", ex.StatusCode);
                return Results.Redirect("/silpo?error=unavailable");
            }
        });

        app.MapPost("/silpo/disconnect", async (HttpContext context, IAntiforgery antiforgery, SilpoOAuth oauth) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }

            // The stub must not touch real tokens.
            if (!useStub && UserId(context.User) is { } userId)
            {
                await oauth.DisconnectAsync(userId, context.RequestAborted);
            }

            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect("/silpo");
        });
    }

    public static string? UserId(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier);

    private static string NewUserId() => Guid.NewGuid().ToString("N");

    private static Task SignInAsync(HttpContext context, string userId) => context.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, userId) },
            CookieAuthenticationDefaults.AuthenticationScheme)),
        new AuthenticationProperties { IsPersistent = true });

    private static CookieOptions AttemptCookieOptions(HttpContext context) => new()
    {
        HttpOnly = true,
        Secure = context.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        Path = "/silpo",
        MaxAge = TimeSpan.FromMinutes(15)
    };
}
