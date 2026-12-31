using System.Threading.RateLimiting;
using BuyAndCook.Web.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;

namespace BuyAndCook.Web.Api;

/// <summary>Everything that makes /api differ from the web pages: bearer sign-in, CORS, limits, no HTML errors.</summary>
public static class ApiSetup
{
    public const string AuthLimit = "auth";
    public const string Cors = "api";
    private const string Scheme = "app";
    private const string ResetLimitPage = """
        <!DOCTYPE html>
        <html lang="uk">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1.0">
        <title>Новий пароль · BuyAndCook</title>
        <link rel="stylesheet" href="/app.css">
        <link rel="stylesheet" href="/ui.css">
        </head>
        <body>
        <div class="ui">
        <header class="ui-header"><a class="ui-wordmark" href="/">BuyAndCook</a></header>
        <main class="ui-wrap ui-auth">
        <h1 class="ui-display">Новий пароль</h1>
        <p class="ui-error" role="alert">Забагато спроб. Спробуй за хвилину. Потім відкрий посилання з листа ще раз.</p>
        </main>
        </div>
        </body>
        </html>
        """;

    public static void AddApi(this WebApplicationBuilder builder)
    {
        // Bearer tokens under /api, the cookie everywhere else: an API call is never answered with a redirect.
        builder.Services.AddAuthentication(Scheme)
            .AddPolicyScheme(Scheme, null, options => options.ForwardDefaultSelector = context =>
                IsApi(context) ? IdentityConstants.BearerScheme : IdentityConstants.ApplicationScheme)
            .AddBearerToken(IdentityConstants.BearerScheme);

        var origins = builder.Configuration["Cors:Origins"] is { Length: > 0 } configured ? configured : "http://localhost:8081";
        builder.Services.AddCors(options => options.AddPolicy(Cors, policy => policy
            .WithOrigins(origins.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .AllowAnyHeader()
            .AllowAnyMethod()));

        var perMinute = builder.Configuration.GetValue("RateLimits:AuthPerMinute", 20);
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                // The password forms answer on their own pages, with nothing of the form in the address.
                var target = context.HttpContext.Request.Path.Value!.TrimEnd('/').ToLowerInvariant();
                if (target is "/reset-password")
                {
                    // Answered here: a redirect to the same page would be limited again.
                    context.HttpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
                    context.HttpContext.Response.Headers.CacheControl = "no-store";
                    context.HttpContext.Response.ContentType = "text/html; charset=utf-8";
                    await context.HttpContext.Response.WriteAsync(ResetLimitPage, cancellationToken);
                }
                else if (target is "/account/link")
                {
                    context.HttpContext.Response.Redirect("/link-account?error=limit");
                }
                else if (target is "/account/confirm-email")
                {
                    // Without the code: the page asks to open the letter's link again.
                    context.HttpContext.Response.Redirect("/confirm-email?error=limit");
                }
                else if (target is "/account/forgot-password" or "/account/reset-password" or "/account/set-password")
                {
                    context.HttpContext.Response.Redirect($"{target["/account".Length..]}?error=limit");
                }
                else if (!IsApi(context.HttpContext))
                {
                    var request = context.HttpContext.Request;
                    var address = target == "/account/change-email" ? "/profile?error=limit" : AccountEndpoints.LoginAddress("limit", null);
                    // The limiter runs before the antiforgery check: a foreign post must not fill in this guest's page.
                    try
                    {
                        if (request.HasFormContentType && await context.HttpContext.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(context.HttpContext))
                        {
                            var form = await request.ReadFormAsync(cancellationToken);
                            // Routing ignores case and a trailing slash.
                            var path = request.Path.Value!.TrimEnd('/').ToLowerInvariant();
                            AccountEndpoints.KeepEmail(context.HttpContext, path, form["email"]);
                            // The last part of /account/... tells the login page which form to put the message next to.
                            address = path == "/account/change-email" ? "/profile?error=limit"
                                : AccountEndpoints.LoginAddress($"limit-{path.Split('/')[^1]}", form["returnUrl"], new(form["add"], form["save"]));
                        }
                    }
                    catch (Exception exception) when (exception is InvalidDataException or BadHttpRequestException or AntiforgeryValidationException)
                    {
                        // An unreadable form is a post without fields.
                    }

                    context.HttpContext.Response.Redirect(address);
                }
            };
            options.AddPolicy(AuthLimit, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1) }));
        });
    }

    /// <summary>Call after the web error pages are registered, so that these take over for /api.</summary>
    public static void UseApi(this WebApplication app)
    {
        app.UseWhen(IsApi, api => api.UseExceptionHandler(new ExceptionHandlerOptions
        {
            StatusCodeSelector = exception => exception is BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError,
            ExceptionHandler = context => Results.Problem(statusCode: context.Response.StatusCode).ExecuteAsync(context)
        }));
        app.Use((context, next) =>
        {
            if (IsApi(context) && context.Features.Get<IStatusCodePagesFeature>() is { } pages)
            {
                pages.Enabled = false;
            }

            return next(context);
        });
        app.UseCors();
        app.UseRateLimiter();
    }

    private static bool IsApi(HttpContext context) => context.Request.Path.StartsWithSegments("/api");
}
