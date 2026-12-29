using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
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

        app.MapGet("/silpo/connect", async (HttpContext context, SilpoOAuth oauth, SilpoTokenStore store, SilpoMcpSettings settings, ILoggerFactory loggers) =>
        {
            if (useStub)
            {
                store.SetStubConnected(UserId(context.User)!, true);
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
        }).RequireAuthorization();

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
                if (!await oauth.CompleteAsync(UserId(context.User)!, attempt, code, state, iss, context.RequestAborted))
                {
                    return Results.Redirect("/silpo?error=failed");
                }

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
        }).RequireAuthorization();

        app.MapPost("/silpo/disconnect", async (HttpContext context, IAntiforgery antiforgery, SilpoOAuth oauth, SilpoTokenStore store) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }

            // The stub must not touch real tokens.
            if (useStub)
            {
                store.SetStubConnected(UserId(context.User)!, false);
            }
            else
            {
                await oauth.DisconnectAsync(UserId(context.User)!, context.RequestAborted);
            }

            return Results.Redirect("/silpo");
        }).RequireAuthorization();
    }

    public static string? UserId(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier);

    private static CookieOptions AttemptCookieOptions(HttpContext context) => new()
    {
        HttpOnly = true,
        Secure = context.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        Path = "/silpo",
        MaxAge = TimeSpan.FromMinutes(15)
    };
}
