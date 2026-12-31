using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using BuyAndCook.Web.Api;
using BuyAndCook.Web.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace BuyAndCook.Web.Services;

/// <summary>A letter of an email change: to the new address with the code of its link, or, without one, the notice to the old.</summary>
public sealed record EmailChangeLetter(string? Code);

/// <summary>Form posts behind /profile and /confirm-email. Not mapped while there is no mail.</summary>
public static class EmailChange
{
    public const string Form = "/account/change-email";

    // A password added by an open session alone proves nothing: it must not move the account to another address. The
    // mark is a user token, set by /account/set-password and removed by the reset letter.
    public const string MarkProvider = "BuyAndCook";
    public const string MarkName = "PasswordAddedBySession";

    public static async Task<bool> PasswordUnprovenAsync(UserManager<IdentityUser> users, IdentityUser user) =>
        await users.GetAuthenticationTokenAsync(user, MarkProvider, MarkName) != null;

    public static void MapEmailChange(this WebApplication app)
    {
        if (!app.Services.GetRequiredService<PasswordResetSettings>().Enabled)
        {
            return;
        }

        var limited = app.MapGroup("/account").RequireRateLimiting(ApiSetup.AuthLimit);
        // The new address is not looked up here: the answer and its time would tell whether it has an account.
        limited.MapPost("/change-email", async (HttpContext context, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
            LetterLimiter limiter, PasswordResetQueue queue, IDataProtectionProvider protection, ILogger<PasswordResetQueue> logger,
            [FromForm] string? email, [FromForm] string? password) =>
        {
            if (await signIn.ValidateSecurityStampAsync(context.User) is not { } user)
            {
                return Results.LocalRedirect("/login?returnUrl=%2Fprofile");
            }

            // A provider-only account has nothing to prove itself with: the page says what to do first.
            if (!await users.HasPasswordAsync(user) || await PasswordUnprovenAsync(users, user))
            {
                return Results.LocalRedirect("/profile");
            }

            email = email?.Trim() ?? "";
            IResult Refuse(string error)
            {
                if (email.Length <= 256)
                {
                    AccountEndpoints.KeepEmail(context, Form, email);
                }

                return Results.LocalRedirect($"/profile?error={error}");
            }

            var proven = await signIn.CheckPasswordSignInAsync(user, password ?? "", lockoutOnFailure: true);
            if (!proven.Succeeded)
            {
                return Refuse(proven.IsLockedOut ? "locked" : "password");
            }

            // The address becomes the user name too, so it has to pass that rule now, not after the letter.
            if (email.Length > 256 || !new EmailAddressAttribute().IsValid(email)
                || !email.All(users.Options.User.AllowedUserNameCharacters.Contains))
            {
                return Refuse("email");
            }

            if (string.Equals(email, user.Email, StringComparison.OrdinalIgnoreCase))
            {
                return Refuse("same");
            }

            // Counted apart from reset letters: the person who has just set a password through one need not wait.
            if (!limiter.TryTake($"change:{user.Id}"))
            {
                return Refuse("wait");
            }

            var token = await users.GenerateChangeEmailTokenAsync(user, email);
            // One sealed value: no address appears in the link or in a log of it.
            var code = Protector(protection).Protect($"{user.Id}\n{email}\n{token}");
            // The place is never given back: whether it was would tell what happened to the address.
            if (!queue.TryAdd(email, new(code)))
            {
                logger.LogWarning("An email change request was dropped: the queue is full.");
                return Refuse("wait");
            }

            return Results.LocalRedirect("/profile?sent=1");
        });

        limited.MapPost("/confirm-email", async (HttpContext context, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
            AppDbContext db, PasswordResets resets, PasswordResetQueue queue, IDataProtectionProvider protection,
            ILogger<PasswordResetQueue> logger,
            [FromForm] string? code) =>
        {
            if (await signIn.ValidateSecurityStampAsync(context.User) is not { } user)
            {
                return Results.LocalRedirect(QueryHelpers.AddQueryString("/login", "returnUrl",
                    QueryHelpers.AddQueryString("/confirm-email", "code", code ?? "")));
            }

            // Only the account that asked: the owner of a mistyped address must not get it.
            if (Read(protection, code) is not var (userId, email, token) || userId != user.Id)
            {
                return Results.LocalRedirect("/confirm-email?error=link");
            }

            if (await PasswordUnprovenAsync(users, user))
            {
                return Results.LocalRedirect("/profile");
            }

            var previous = user.Email!;
            // Set on the tracked user, so that the one save of ChangeEmailAsync writes both or nothing.
            user.UserName = email;
            try
            {
                var result = await users.ChangeEmailAsync(user, email, token);
                if (!result.Succeeded)
                {
                    var error = result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.InvalidToken)) ? "link"
                        : result.Errors.Any(error => error.Code.StartsWith("Duplicate")) ? "taken"
                        : "save";
                    return Results.LocalRedirect($"/confirm-email?error={error}");
                }
            }
            catch (DbUpdateException exception)
            {
                // The address may have been registered between the check and the save: the unique index refuses it.
                var name = users.NormalizeName(email);
                if (await db.Users.AnyAsync(other => other.NormalizedUserName == name && other.Id != user.Id))
                {
                    return Results.LocalRedirect("/confirm-email?error=taken");
                }

                logger.LogError("An email change was not saved: {Error}", exception.InnerException?.GetType().Name);
                return Results.LocalRedirect("/confirm-email?error=save");
            }

            // As after a password reset: other sessions end and open pages ask again. This browser gets a new cookie.
            resets.Happened();
            await signIn.RefreshSignInAsync(user);
            // Sent after the answer: a failed letter does not undo the change.
            if (!queue.TryAdd(previous, new(null)))
            {
                logger.LogWarning("An email change notice was dropped: the queue is full.");
            }

            return Results.LocalRedirect("/profile?changed=1");
        });
    }

    /// <summary>What the code of a link says, or null when the link is damaged.</summary>
    internal static (string UserId, string Email, string Token)? Read(IDataProtectionProvider protection, string? code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return null;
        }

        try
        {
            var parts = Protector(protection).Unprotect(code).Split('\n');
            return (parts[0], parts[1], parts[2]);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static IDataProtector Protector(IDataProtectionProvider protection) => protection.CreateProtector("BuyAndCook.EmailChange.v1");
}
