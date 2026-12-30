using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Identity;

namespace BuyAndCook.Web.Services;

/// <summary>Google and Facebook sign-in. A provider is on only when both of its keys are configured.</summary>
public static class SocialSignIn
{
    public static void AddSocialSignIn(this WebApplicationBuilder builder)
    {
        var authentication = builder.Services.AddAuthentication();
        var google = builder.Configuration.GetSection("Authentication:Google");
        if (google["ClientId"] is { Length: > 0 } clientId && google["ClientSecret"] is { Length: > 0 } clientSecret)
        {
            authentication.AddGoogle(options =>
            {
                options.ClientId = clientId;
                options.ClientSecret = clientSecret;
                Configure(options);
            });
        }

        var facebook = builder.Configuration.GetSection("Authentication:Facebook");
        if (facebook["AppId"] is { Length: > 0 } appId && facebook["AppSecret"] is { Length: > 0 } appSecret)
        {
            authentication.AddFacebook(options =>
            {
                options.AppId = appId;
                options.AppSecret = appSecret;
                Configure(options);
            });
        }
    }

    private static void Configure(OAuthOptions options)
    {
        options.SignInScheme = IdentityConstants.ExternalScheme;
        // Cancelling on the provider's page is not a server error.
        options.Events.OnRemoteFailure = context =>
        {
            // A failure after a valid return (the provider's token or user request) leaves Properties empty.
            var properties = context.Properties ?? options.StateDataFormat.Unprotect(context.Request.Query["state"]);
            context.Response.Redirect(AccountEndpoints.LoginAddress("external",
                properties?.GetString("returnUrl"),
                GuestAction.From(properties)));
            context.HandleResponse();
            return Task.CompletedTask;
        };
    }
}
