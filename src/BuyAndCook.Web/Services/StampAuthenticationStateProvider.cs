using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Identity;

namespace BuyAndCook.Web.Services;

/// <summary>
/// An open page keeps the user it started with. This drops it soon after the account's security stamp changes
/// (a password reset), as the cookie check does for new requests. The database is asked only after a reset: an idle
/// tab must not keep Neon's free database awake.
/// </summary>
public sealed class StampAuthenticationStateProvider(ILoggerFactory loggers, IServiceScopeFactory scopes, PasswordResets resets)
    : RevalidatingServerAuthenticationStateProvider(loggers)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly ILogger _logger = loggers.CreateLogger<StampAuthenticationStateProvider>();

    // Back by two intervals: this page may have been loaded with a cookie that was not yet checked after a reset.
    private DateTimeOffset _checked = resets.Now - 2 * Interval;

    protected override TimeSpan RevalidationInterval => Interval;

    protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken)
    {
        if (resets.Last < _checked)
        {
            return true;
        }

        try
        {
            var started = resets.Now;
            await using var scope = scopes.CreateAsyncScope();
            var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>();
            var valid = await signIn.ValidateSecurityStampAsync(authenticationState.User) != null;
            if (!cancellationToken.IsCancellationRequested)
            {
                _checked = started;
                return valid;
            }

            // The state was replaced meanwhile (a reconnect), and false still signs the page out: the new state
            // decides. _checked stays, so the check of the new state asks too.
            return valid || await signIn.ValidateSecurityStampAsync((await GetAuthenticationStateAsync()).User) != null;
        }
        catch (Exception exception)
        {
            // An unreachable database must not sign everyone out.
            _logger.LogError(exception, "Could not check an open page's account.");
            return true;
        }
    }
}
