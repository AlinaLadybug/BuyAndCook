using System.Security.Claims;
using System.Security.Cryptography;
using BuyAndCook.Application.Abstractions;
using BuyAndCook.Web.Api;
using BuyAndCook.Web.Data;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;

namespace BuyAndCook.Web.Services;

/// <summary>Form posts behind the login page: a Blazor circuit cannot set the sign-in cookie itself.</summary>
public static class AccountEndpoints
{
    private const string EmailCookie = "login-email";
    private static readonly TimeSpan EmailLifetime = TimeSpan.FromMinutes(5);

    public static void MapAccount(this WebApplication app)
    {
        var limited = app.MapGroup("/account").RequireRateLimiting(ApiSetup.AuthLimit);
        limited.MapPost("/login", async (HttpContext context, SignInManager<IdentityUser> signIn,
            [FromForm] string email, [FromForm] string password, [FromForm] string? returnUrl, [FromForm] string? add) =>
        {
            var result = await signIn.PasswordSignInAsync(email, password, isPersistent: true, lockoutOnFailure: true);
            if (!result.Succeeded)
            {
                KeepEmail(context, "/account/login", email);
                return Results.LocalRedirect(LoginAddress("login", returnUrl, add));
            }

            ForgetEmail(context);
            await AddToPlanAsync(context, add);
            return Results.LocalRedirect(Local(returnUrl));
        });

        limited.MapPost("/register", async (HttpContext context, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
            [FromForm] string email, [FromForm] string password, [FromForm] string? returnUrl, [FromForm] string? add) =>
        {
            var user = new IdentityUser { UserName = email, Email = email };
            var result = await users.CreateAsync(user, password);
            if (!result.Succeeded)
            {
                KeepEmail(context, "/account/register", email);
                return Results.LocalRedirect(LoginAddress(CreationError(result), returnUrl, add));
            }

            await signIn.SignInAsync(user, isPersistent: true);
            ForgetEmail(context);
            await AddToPlanAsync(context, add);
            return Results.LocalRedirect(Local(returnUrl));
        });

        limited.MapPost("/external", async (SignInManager<IdentityUser> signIn,
            [FromForm] string provider, [FromForm] string? returnUrl, [FromForm] string? add) =>
        {
            if (!(await signIn.GetExternalAuthenticationSchemesAsync()).Any(scheme => scheme.Name == provider))
            {
                return Results.LocalRedirect(LoginAddress("external", returnUrl, add));
            }

            var callback = $"/account/external-callback?returnUrl={Uri.EscapeDataString(Local(returnUrl))}";
            var properties = signIn.ConfigureExternalAuthenticationProperties(provider, callback);
            // Kept in the protected state, so the callback address cannot be used to change a plan.
            properties.Items["returnUrl"] = returnUrl;
            properties.Items["add"] = add;
            return Results.Challenge(properties, [provider]);
        });

        app.MapGet("/account/external-callback", async (HttpContext context,
            UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, string? returnUrl) =>
        {
            var info = await signIn.GetExternalLoginInfoAsync();
            await context.SignOutAsync(IdentityConstants.ExternalScheme);
            var properties = info?.AuthenticationProperties;
            var add = properties?.GetString("add");
            // For the login page: only what the guest really sent, not the "/" the callback falls back to.
            var asked = properties?.GetString("returnUrl");
            if (info?.Principal.FindFirstValue(ClaimTypes.Email) is not { } email)
            {
                return Results.LocalRedirect(LoginAddress("external", asked, add));
            }

            var known = await signIn.ExternalLoginSignInAsync(info.LoginProvider, info.ProviderKey, isPersistent: true);
            if (known.Succeeded)
            {
                ForgetEmail(context);
                await AddToPlanAsync(context, add);
                return Results.LocalRedirect(Local(returnUrl));
            }

            // An existing account is never linked by email alone: sign-up does not confirm addresses,
            // so whoever registered it first would share it with the real owner of the address.
            var user = new IdentityUser { UserName = email, Email = email };
            var created = await users.CreateAsync(user);
            if (!created.Succeeded)
            {
                // There is no password here, so anything but a taken or refused address is a failed sign-in.
                var error = CreationError(created);
                return Results.LocalRedirect(LoginAddress(error == "register" ? "external" : $"{error}-external", asked, add));
            }

            await users.AddLoginAsync(user, info);
            await signIn.SignInAsync(user, isPersistent: true);
            ForgetEmail(context);
            await AddToPlanAsync(context, add);
            return Results.LocalRedirect(Local(returnUrl));
        });

        app.MapPost("/account/logout", async (HttpContext context, IAntiforgery antiforgery, SignInManager<IdentityUser> signIn) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }

            await signIn.SignOutAsync();
            return Results.LocalRedirect("/");
        });
    }

    private static string CreationError(IdentityResult result) =>
        result.Errors.Any(error => error.Code.StartsWith("Duplicate")) ? "exists"
        : result.Errors.Any(error => error.Code is "InvalidUserName" or "InvalidEmail") ? "email"
        : "register";

    /// <summary>The login page with what a second try needs to finish the guest's action.</summary>
    internal static string LoginAddress(string error, string? returnUrl, string? add)
    {
        var path = $"/login?error={error}";
        if (!string.IsNullOrEmpty(returnUrl) && Local(returnUrl) == returnUrl)
        {
            path = QueryHelpers.AddQueryString(path, "returnUrl", returnUrl);
        }

        return string.IsNullOrEmpty(add) ? path : QueryHelpers.AddQueryString(path, "add", add);
    }

    // A failed form gets its email back through a short-lived cookie: an address would reach logs and history.
    internal static void KeepEmail(HttpContext context, string form, string? email)
    {
        if (!string.IsNullOrEmpty(email))
        {
            context.Response.Cookies.Append(EmailCookie,
                EmailProtector(context).Protect($"{form}\n{email}", EmailLifetime), EmailCookieOptions(context));
        }
    }

    /// <summary>The kept email and the form it was typed into. Reading erases it.</summary>
    internal static (string? Form, string? Email) TakeEmail(HttpContext context)
    {
        if (context.Request.Cookies[EmailCookie] is not { } cookie)
        {
            return default;
        }

        ForgetEmail(context);
        try
        {
            var parts = EmailProtector(context).Unprotect(cookie).Split('\n', 2);
            return (parts[0], parts[1]);
        }
        catch (CryptographicException)
        {
            return default;
        }
    }

    private static void ForgetEmail(HttpContext context) =>
        context.Response.Cookies.Delete(EmailCookie, EmailCookieOptions(context));

    private static ITimeLimitedDataProtector EmailProtector(HttpContext context) => context.RequestServices
        .GetRequiredService<IDataProtectionProvider>().CreateProtector("BuyAndCook.Login.Email.v1").ToTimeLimitedDataProtector();

    private static CookieOptions EmailCookieOptions(HttpContext context) => new()
    {
        HttpOnly = true,
        Secure = context.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        Path = "/login",
        MaxAge = EmailLifetime
    };

    // Where "browse without signing in" leads: back to the catalogue, never to a page that needs an account.
    internal static string GuestAddress(string? returnUrl) =>
        Local(returnUrl) is var url && (url == "/" || url.StartsWith("/?")) ? url : "/";

    // The sign-in has already happened, so a failure here is logged and does not stop it.
    private static async Task AddToPlanAsync(HttpContext context, string? recipeId)
    {
        if (string.IsNullOrEmpty(recipeId))
        {
            return;
        }

        var services = context.RequestServices;
        try
        {
            var recipes = await services.GetRequiredService<IRecipeProvider>().GetRecipesAsync();
            if (recipes.Any(recipe => recipe.Id == recipeId))
            {
                // SignInManager has already put the signed-in user on the request.
                var userId = services.GetRequiredService<UserManager<IdentityUser>>().GetUserId(context.User)!;
                await services.GetRequiredService<UserStore>().AddToPlanAsync(userId, recipeId);
            }
        }
        catch (Exception exception)
        {
            services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AccountEndpoints))
                .LogError(exception, "Could not add the recipe to the plan after sign-in.");
        }
    }

    // Only paths of this app: a return address must not send the guest elsewhere.
    // Printable ASCII only: browsers drop tabs and newlines, and a redirect header cannot carry the rest.
    private static string Local(string? url) =>
        url is ['/', ..] && !url.StartsWith("//") && !url.StartsWith("/\\") && !url.Any(c => c is < ' ' or > '~') ? url : "/";
}
