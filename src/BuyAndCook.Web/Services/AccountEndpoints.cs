using System.Security.Claims;
using BuyAndCook.Application.Abstractions;
using BuyAndCook.Web.Api;
using BuyAndCook.Web.Data;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;

namespace BuyAndCook.Web.Services;

/// <summary>Form posts behind the login page: a Blazor circuit cannot set the sign-in cookie itself.</summary>
public static class AccountEndpoints
{
    public static void MapAccount(this WebApplication app)
    {
        var limited = app.MapGroup("/account").RequireRateLimiting(ApiSetup.AuthLimit);
        limited.MapPost("/login", async (HttpContext context, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
            [FromForm] string email, [FromForm] string password, [FromForm] string? returnUrl, [FromForm] string? add) =>
        {
            var result = await signIn.PasswordSignInAsync(email, password, isPersistent: true, lockoutOnFailure: true);
            if (!result.Succeeded)
            {
                return Results.LocalRedirect(LoginAddress("login", returnUrl, add));
            }

            await AddToPlanAsync(context, (await users.FindByNameAsync(email))!, add);
            return Results.LocalRedirect(Local(returnUrl));
        });

        limited.MapPost("/register", async (HttpContext context, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
            [FromForm] string email, [FromForm] string password, [FromForm] string? returnUrl, [FromForm] string? add) =>
        {
            var user = new IdentityUser { UserName = email, Email = email };
            var result = await users.CreateAsync(user, password);
            if (!result.Succeeded)
            {
                var error = result.Errors.Any(error => error.Code.StartsWith("Duplicate")) ? "exists" : "register";
                return Results.LocalRedirect(LoginAddress(error, returnUrl, add));
            }

            await signIn.SignInAsync(user, isPersistent: true);
            await AddToPlanAsync(context, user, add);
            return Results.LocalRedirect(Local(returnUrl));
        });

        limited.MapPost("/external", (SignInManager<IdentityUser> signIn,
            [FromForm] string provider, [FromForm] string? returnUrl, [FromForm] string? add) =>
        {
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
                await AddToPlanAsync(context, (await users.FindByLoginAsync(info.LoginProvider, info.ProviderKey))!, add);
                return Results.LocalRedirect(Local(returnUrl));
            }

            // An existing account is never linked by email alone: sign-up does not confirm addresses,
            // so whoever registered it first would share it with the real owner of the address.
            var user = new IdentityUser { UserName = email, Email = email };
            if (!(await users.CreateAsync(user)).Succeeded)
            {
                return Results.LocalRedirect(LoginAddress("exists", asked, add));
            }

            await users.AddLoginAsync(user, info);
            await signIn.SignInAsync(user, isPersistent: true);
            await AddToPlanAsync(context, user, add);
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

    // Where "browse without signing in" leads: back to the catalogue, never to a page that needs an account.
    internal static string GuestAddress(string? returnUrl) =>
        Local(returnUrl) is var url && (url == "/" || url.StartsWith("/?")) ? url : "/";

    // The sign-in has already happened, so a failure here is logged and does not stop it.
    private static async Task AddToPlanAsync(HttpContext context, IdentityUser user, string? recipeId)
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
                await services.GetRequiredService<UserStore>().AddToPlanAsync(user.Id, recipeId);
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
