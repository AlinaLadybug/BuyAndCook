using BuyAndCook.Web.Api;
using Microsoft.AspNetCore.Antiforgery;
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
