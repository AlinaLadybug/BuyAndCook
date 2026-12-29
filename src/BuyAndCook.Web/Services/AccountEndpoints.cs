using System.Security.Claims;
using BuyAndCook.Web.Api;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace BuyAndCook.Web.Services;

/// <summary>Form posts behind the login page: a Blazor circuit cannot set the sign-in cookie itself.</summary>
public static class AccountEndpoints
{
    public static void MapAccount(this WebApplication app)
    {
        var limited = app.MapGroup("/account").RequireRateLimiting(ApiSetup.AuthLimit);
        limited.MapPost("/login", async (SignInManager<IdentityUser> signIn,
            [FromForm] string email, [FromForm] string password, [FromForm] string? returnUrl) =>
        {
            var result = await signIn.PasswordSignInAsync(email, password, isPersistent: true, lockoutOnFailure: true);
            return Results.LocalRedirect(result.Succeeded ? Local(returnUrl) : "/login?error=login");
        });

        limited.MapPost("/register", async (UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
            [FromForm] string email, [FromForm] string password, [FromForm] string? returnUrl) =>
        {
            var user = new IdentityUser { UserName = email, Email = email };
            var result = await users.CreateAsync(user, password);
            if (!result.Succeeded)
            {
                return Results.LocalRedirect(result.Errors.Any(error => error.Code.StartsWith("Duplicate"))
                    ? "/login?error=exists"
                    : "/login?error=register");
            }

            await signIn.SignInAsync(user, isPersistent: true);
            return Results.LocalRedirect(Local(returnUrl));
        });

        limited.MapPost("/external", (SignInManager<IdentityUser> signIn,
            [FromForm] string provider, [FromForm] string? returnUrl) =>
        {
            var callback = $"/account/external-callback?returnUrl={Uri.EscapeDataString(Local(returnUrl))}";
            return Results.Challenge(signIn.ConfigureExternalAuthenticationProperties(provider, callback), [provider]);
        });

        app.MapGet("/account/external-callback", async (HttpContext context,
            UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, string? returnUrl) =>
        {
            var info = await signIn.GetExternalLoginInfoAsync();
            await context.SignOutAsync(IdentityConstants.ExternalScheme);
            if (info?.Principal.FindFirstValue(ClaimTypes.Email) is not { } email)
            {
                return Results.LocalRedirect("/login?error=external");
            }

            var known = await signIn.ExternalLoginSignInAsync(info.LoginProvider, info.ProviderKey, isPersistent: true);
            if (known.Succeeded)
            {
                return Results.LocalRedirect(Local(returnUrl));
            }

            // An existing account is never linked by email alone: sign-up does not confirm addresses,
            // so whoever registered it first would share it with the real owner of the address.
            var user = new IdentityUser { UserName = email, Email = email };
            if (!(await users.CreateAsync(user)).Succeeded)
            {
                return Results.LocalRedirect("/login?error=exists");
            }

            await users.AddLoginAsync(user, info);
            await signIn.SignInAsync(user, isPersistent: true);
            return Results.LocalRedirect(Local(returnUrl));
        });

        app.MapPost("/account/logout", async (HttpContext context, IAntiforgery antiforgery, SignInManager<IdentityUser> signIn) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }

            await signIn.SignOutAsync();
            return Results.LocalRedirect("/login");
        });
    }

    // Only paths of this app: a return address must not send the guest elsewhere.
    private static string Local(string? url) =>
        url is ['/', ..] && !url.StartsWith("//") && !url.StartsWith("/\\") ? url : "/";
}
