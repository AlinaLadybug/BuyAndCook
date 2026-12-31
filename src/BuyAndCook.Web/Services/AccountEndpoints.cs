using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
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
            [FromForm] string email, [FromForm] string password, [FromForm] string? returnUrl, [FromForm] string? add, [FromForm] string? save) =>
        {
            var result = await signIn.PasswordSignInAsync(email, password, isPersistent: true, lockoutOnFailure: true);
            if (!result.Succeeded)
            {
                KeepEmail(context, "/account/login", email);
                return Results.LocalRedirect(LoginAddress("login", returnUrl, new(add, save)));
            }

            // A provider sign-in left waiting on /link-account must not apply the guest's action again.
            await context.SignOutAsync(IdentityConstants.ExternalScheme);
            ForgetEmail(context);
            return await CompleteAsync(context, new(add, save), returnUrl);
        });

        limited.MapPost("/register", async (HttpContext context, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
            [FromForm] string email, [FromForm] string password, [FromForm] string? returnUrl, [FromForm] string? add, [FromForm] string? save) =>
        {
            var user = new IdentityUser { UserName = email, Email = email };
            var result = await users.CreateAsync(user, password);
            if (!result.Succeeded)
            {
                KeepEmail(context, "/account/register", email);
                return Results.LocalRedirect(LoginAddress(CreationError(result), returnUrl, new(add, save)));
            }

            await signIn.SignInAsync(user, isPersistent: true);
            ForgetEmail(context);
            return await CompleteAsync(context, new(add, save), returnUrl);
        });

        limited.MapPost("/external", async (SignInManager<IdentityUser> signIn,
            [FromForm] string provider, [FromForm] string? returnUrl, [FromForm] string? add, [FromForm] string? save) =>
        {
            if (!(await signIn.GetExternalAuthenticationSchemesAsync()).Any(scheme => scheme.Name == provider))
            {
                return Results.LocalRedirect(LoginAddress("external", returnUrl, new(add, save)));
            }

            var callback = $"/account/external-callback?returnUrl={Uri.EscapeDataString(Local(returnUrl))}";
            var properties = signIn.ConfigureExternalAuthenticationProperties(provider, callback);
            // Kept in the protected state, so the callback address cannot be used to change a plan or the saved recipes.
            properties.Items["returnUrl"] = returnUrl;
            new GuestAction(add, save).Keep(properties);
            return Results.Challenge(properties, [provider]);
        });

        app.MapGet("/account/external-callback", async (HttpContext context,
            UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, string? returnUrl) =>
        {
            var info = await signIn.GetExternalLoginInfoAsync();
            // The provider's cookie is dropped on every path but one: the way to /link-account.
            Task ForgetProviderAsync() => context.SignOutAsync(IdentityConstants.ExternalScheme);
            var properties = info?.AuthenticationProperties;
            var action = GuestAction.From(properties);
            // For the login page: only what the guest really sent, not the "/" the callback falls back to.
            var asked = properties?.GetString("returnUrl");
            if (info?.Principal.FindFirstValue(ClaimTypes.Email) is not { } email)
            {
                await ForgetProviderAsync();
                return Results.LocalRedirect(LoginAddress("external", asked, action));
            }

            var known = await signIn.ExternalLoginSignInAsync(info.LoginProvider, info.ProviderKey, isPersistent: true);
            if (known.Succeeded)
            {
                await ForgetProviderAsync();
                ForgetEmail(context);
                return await CompleteAsync(context, action, returnUrl);
            }

            // Already linked, so there is nothing to link: refused as the password form refuses it.
            if (known.IsLockedOut || known.RequiresTwoFactor)
            {
                await ForgetProviderAsync();
                return Results.LocalRedirect(LoginAddress("login", asked, action));
            }

            // An existing account is never linked by email alone: sign-up does not confirm addresses and Facebook
            // does not vouch for them, so the person proves the account's password once, on /link-account.
            var user = new IdentityUser { UserName = email, Email = email };
            var created = await users.CreateAsync(user);
            if (!created.Succeeded)
            {
                // There is no password here, so anything but a taken or refused address is a failed sign-in.
                var error = CreationError(created);
                if (error == "exists" && await users.FindByEmailAsync(email) is { } existing && await users.HasPasswordAsync(existing))
                {
                    return Results.LocalRedirect("/link-account");
                }

                await ForgetProviderAsync();
                return Results.LocalRedirect(LoginAddress(error == "register" ? "external" : $"{error}-external", asked, action));
            }

            await ForgetProviderAsync();
            await users.AddLoginAsync(user, info);
            await signIn.SignInAsync(user, isPersistent: true);
            ForgetEmail(context);
            return await CompleteAsync(context, action, returnUrl);
        });

        limited.MapPost("/link", async (HttpContext context, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
            [FromForm] string? password) =>
        {
            if (await PendingLinkAsync(users, signIn) is not var (info, user))
            {
                return Results.LocalRedirect(LoginAddress("external", null));
            }

            // The website has no second step, so an account that asks for one is refused like a wrong password.
            var result = await signIn.CheckPasswordSignInAsync(user, password ?? "", lockoutOnFailure: true);
            if (!result.Succeeded || user.TwoFactorEnabled)
            {
                return Results.LocalRedirect("/link-account?error=login");
            }

            var properties = info.AuthenticationProperties;
            var action = GuestAction.From(properties);
            var asked = properties?.GetString("returnUrl");
            var added = await users.AddLoginAsync(user, info);
            await context.SignOutAsync(IdentityConstants.ExternalScheme);
            if (!added.Succeeded)
            {
                return Results.LocalRedirect(LoginAddress("external", asked, action));
            }

            await signIn.SignInAsync(user, isPersistent: true);
            ForgetEmail(context);
            return await CompleteAsync(context, action, asked);
        });

        limited.MapPost("/set-password", async (HttpContext context, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
            [FromForm] string? password) =>
        {
            // Checked against the database now: a revoked cookie lives on for a minute, too long to add a password with.
            if (await signIn.ValidateSecurityStampAsync(context.User) is not { } user)
            {
                return Results.LocalRedirect("/login?returnUrl=%2Fset-password");
            }

            // Marked before the password is there, so that no failure in between leaves it unmarked (see EmailChange).
            if (!await users.HasPasswordAsync(user)
                && !(await users.SetAuthenticationTokenAsync(user, EmailChange.MarkProvider, EmailChange.MarkName, "1")).Succeeded)
            {
                return Results.LocalRedirect("/set-password?error=password");
            }

            // Adds only: AddPasswordAsync refuses an account that has a password already.
            var result = await users.AddPasswordAsync(user, password ?? "");
            if (!result.Succeeded)
            {
                return Results.LocalRedirect(result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.UserAlreadyHasPassword))
                    ? "/set-password"
                    : "/set-password?error=password");
            }

            // The new password changed the security stamp: without a new cookie this session would end.
            await signIn.RefreshSignInAsync(user);
            return Results.LocalRedirect("/set-password?done=1");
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

    /// <summary>The provider sign-in that waits for the password of the account with its email, or null.</summary>
    internal static async Task<(ExternalLoginInfo Info, IdentityUser User)?> PendingLinkAsync(
        UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn) =>
        await signIn.GetExternalLoginInfoAsync() is { } info
        && info.Principal.FindFirstValue(ClaimTypes.Email) is { } email
        && await users.FindByEmailAsync(email) is { } user
        && await users.HasPasswordAsync(user)
            ? (info, user)
            : null;

    private static string CreationError(IdentityResult result) =>
        result.Errors.Any(error => error.Code.StartsWith("Duplicate")) ? "exists"
        : result.Errors.Any(error => error.Code is "InvalidUserName" or "InvalidEmail") ? "email"
        : "register";

    /// <summary>The login page with what a second try needs to finish the guest's action.</summary>
    internal static string LoginAddress(string error, string? returnUrl, GuestAction action = default)
    {
        var path = $"/login?error={error}";
        if (!string.IsNullOrEmpty(returnUrl) && Local(returnUrl) == returnUrl)
        {
            path = QueryHelpers.AddQueryString(path, "returnUrl", returnUrl);
        }

        return action.AddTo(path);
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
        // The profile's change-email form keeps its own; every other form is on the login page.
        Path = context.Request.Path.Value?.TrimEnd('/').ToLowerInvariant() is "/profile" or "/account/change-email" ? "/profile" : "/login",
        MaxAge = EmailLifetime
    };

    // Where "browse without signing in" leads: back to the catalogue, never to a page that needs an account.
    internal static string GuestAddress(string? returnUrl) =>
        Local(returnUrl) is var url && (url == "/" || url.StartsWith("/?") || IsMenus(url)) ? url : "/";

    // The catalogue of menus or one menu, in the forms the router takes. A menu id has no dot, percent sign or
    // slash, so nothing here can lead the browser out of /menus.
    private static bool IsMenus(string url) =>
        Regex.IsMatch(url, @"^/menus(/[a-z0-9-]+)?/?([?#].*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Does what the guest pressed and leads back. The home page is told what could not be done.
    private static async Task<IResult> CompleteAsync(HttpContext context, GuestAction action, string? returnUrl)
    {
        var store = context.RequestServices.GetRequiredService<UserStore>();
        var added = await ApplyAsync(context, action.Add, store.AddToPlanAsync, "add the recipe to the plan");
        var saved = await ApplyAsync(context, action.Save, store.SaveRecipeAsync, "save the recipe");
        var url = Local(returnUrl);
        if ((!added || !saved) && url.Split('?', '#')[0] == "/")
        {
            url = QueryHelpers.AddQueryString(url, "failed", added ? "save" : "add");
        }

        return Results.LocalRedirect(url);
    }

    // False when it was not done. The sign-in has already happened, so a failure is logged and does not stop it.
    private static async Task<bool> ApplyAsync(HttpContext context, string? recipeId, Func<string, string, Task> write, string what)
    {
        if (string.IsNullOrEmpty(recipeId))
        {
            return true;
        }

        var services = context.RequestServices;
        try
        {
            var recipes = await services.GetRequiredService<IRecipeProvider>().GetRecipesAsync();
            if (!recipes.Any(recipe => recipe.Id == recipeId))
            {
                return false;
            }

            // SignInManager has already put the signed-in user on the request.
            var userId = services.GetRequiredService<UserManager<IdentityUser>>().GetUserId(context.User)!;
            await write(userId, recipeId);
            return true;
        }
        catch (Exception exception)
        {
            services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AccountEndpoints))
                .LogError(exception, "Could not {What} after sign-in.", what);
            return false;
        }
    }

    // Only paths of this app: a return address must not send the guest elsewhere.
    // Printable ASCII only: browsers drop tabs and newlines, and a redirect header cannot carry the rest.
    private static string Local(string? url) =>
        url is ['/', ..] && !url.StartsWith("//") && !url.StartsWith("/\\") && !url.Any(c => c is < ' ' or > '~') ? url : "/";
}

/// <summary>What a guest pressed before signing in: the recipe to add to the plan, the recipe to save.</summary>
internal readonly record struct GuestAction(string? Add, string? Save)
{
    public static GuestAction From(AuthenticationProperties? properties) =>
        new(properties?.GetString("add"), properties?.GetString("save"));

    public void Keep(AuthenticationProperties properties)
    {
        properties.Items["add"] = Add;
        properties.Items["save"] = Save;
    }

    public string AddTo(string address)
    {
        if (!string.IsNullOrEmpty(Add))
        {
            address = QueryHelpers.AddQueryString(address, "add", Add);
        }

        return string.IsNullOrEmpty(Save) ? address : QueryHelpers.AddQueryString(address, "save", Save);
    }
}
