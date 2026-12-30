using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Identity;

namespace BuyAndCook.Web.Services;

/// <summary>
/// An open page keeps the user it started with. This drops it soon after the account's security stamp changes
/// (a password reset), as the cookie check does for new requests.
/// </summary>
public sealed class StampAuthenticationStateProvider(ILoggerFactory loggers, IServiceScopeFactory scopes)
    : RevalidatingServerAuthenticationStateProvider(loggers)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly ILogger _logger = loggers.CreateLogger<StampAuthenticationStateProvider>();

    protected override TimeSpan RevalidationInterval => Interval;

    protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>();
            return await signIn.ValidateSecurityStampAsync(authenticationState.User) != null;
        }
        catch (Exception exception)
        {
            // An unreachable database must not sign everyone out.
            _logger.LogError(exception, "Could not check an open page's account.");
            return true;
        }
    }
}
