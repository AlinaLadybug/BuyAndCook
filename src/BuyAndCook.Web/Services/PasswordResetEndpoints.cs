using System.Text;
using BuyAndCook.Web.Api;
using BuyAndCook.Web.Data;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace BuyAndCook.Web.Services;

/// <summary>Form posts behind /forgot-password and /reset-password. Not mapped while the feature is off.</summary>
public static class PasswordResetEndpoints
{
    public static void MapPasswordReset(this WebApplication app)
    {
        if (!app.Services.GetRequiredService<PasswordResetSettings>().Enabled)
        {
            return;
        }

        var limited = app.MapGroup("/account").RequireRateLimiting(ApiSetup.AuthLimit);
        // One answer for every address: nothing is looked up before it.
        limited.MapPost("/forgot-password", ([FromForm] string? email, PasswordResetQueue queue, ILogger<PasswordResetQueue> logger) =>
        {
            if (email is { Length: > 0 and <= 256 } && !queue.TryAdd(email))
            {
                logger.LogWarning("A password reset request was dropped: the queue is full.");
            }

            return Results.LocalRedirect("/forgot-password?sent=1");
        });

        limited.MapPost("/reset-password", async (HttpContext context, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
            AppDbContext db, PasswordResets resets, [FromForm] string? id, [FromForm] string? code, [FromForm] string? password) =>
        {
            if (Decode(code) is not { } token || string.IsNullOrEmpty(id) || await users.FindByIdAsync(id) is not { } user)
            {
                return Results.LocalRedirect("/reset-password?error=link");
            }

            // Everything is changed on the tracked user first, so that the one save of ResetPasswordAsync commits it
            // all or nothing: it saves only after the token and the password are accepted, and nothing else here saves.
            // All tokens go on a first proof of the address. After one, only the mark of a password added by a session:
            // the letter has now proven it (see EmailChange).
            var unproven = !user.EmailConfirmed;
            db.UserTokens.RemoveRange(await db.UserTokens.Where(stored => stored.UserId == user.Id
                && (unproven || stored.LoginProvider == EmailChange.MarkProvider && stored.Name == EmailChange.MarkName))
                .ToListAsync());
            if (!user.EmailConfirmed)
            {
                // A second factor set up before the address was proven would lock its owner out. The only tokens
                // Identity stores are the authenticator key and the recovery codes.
                // A provider linked before that may be a stranger's (Facebook does not verify addresses) and would
                // keep its way in. The owner links theirs again by entering the new password once. A Google link to a
                // gmail address stays: Google alone gives those out, and only to one person ever, and after an email
                // change the link could not be made again.
                var gmail = user.Email!.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase)
                    || user.Email.EndsWith("@googlemail.com", StringComparison.OrdinalIgnoreCase);
                user.TwoFactorEnabled = false;
                db.UserLogins.RemoveRange(await db.UserLogins.Where(login => login.UserId == user.Id
                    && !(gmail && login.LoginProvider == GoogleDefaults.AuthenticationScheme)).ToListAsync());
                user.EmailConfirmed = true;
            }

            user.AccessFailedCount = 0;
            user.LockoutEnd = null;

            // Also changes the security stamp: the token cannot be used again, and old cookies and tokens stop.
            // An account made with Google or Facebook has no password, and this adds one. That is safe although sign-up
            // does not confirm addresses: only the reader of the letter gets here, and whoever had registered someone
            // else's address before loses their password, sessions and linked providers (a gmail address cannot have been
            // somebody else's Google account).
            var result = await users.ResetPasswordAsync(user, token, password ?? "");
            if (!result.Succeeded)
            {
                return result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.InvalidToken))
                    ? Results.LocalRedirect("/reset-password?error=link")
                    // Back to the same page only: the token goes into no other address.
                    : Results.LocalRedirect(QueryHelpers.AddQueryString("/reset-password",
                        new Dictionary<string, string?> { ["id"] = id, ["code"] = code, ["error"] = "password" }));
            }

            resets.Happened();
            if (users.GetUserId(context.User) == user.Id)
            {
                await signIn.SignOutAsync();
            }

            // A proven account keeps its second factor, and the website has no step for it: say so.
            return Results.LocalRedirect(user.TwoFactorEnabled ? "/login?reset=two-factor" : "/login?reset=done");
        });

        if (app.Services.GetService<StubMailer>() is { } stub)
        {
            app.MapGet("/dev/letters", (string to) => stub.Letters.Where(letter => letter.To == to));
        }
    }

    /// <summary>The token of a link, or null when the link is damaged.</summary>
    internal static string? Decode(string? code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(code));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
