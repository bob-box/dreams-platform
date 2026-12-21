using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Borderland.Dreams.Extensions;

public static class MedskapaAuthenticationDefaults
{
    public const string AuthenticationScheme = "Medskapa";
    public const string DefaultDisplayName = "Medskapa";
    public const string ConfigurationSectionPath = "Authentication:Medskapa";
    public const string CallbackPath = "/signin-oidc";
}

public static class AuthenticationExtensions
{
    /// <summary>
    /// Registers the Medskapa OpenID Connect external login scheme when both Authority and ClientId are configured.
    /// </summary>
    public static IServiceCollection AddMedskapaAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var section = configuration.GetSection(MedskapaAuthenticationDefaults.ConfigurationSectionPath);
        var authority = section["Authority"];
        var clientId = section["ClientId"];

        if (string.IsNullOrWhiteSpace(authority) || string.IsNullOrWhiteSpace(clientId))
        {
            return services;
        }

        var displayName = string.IsNullOrWhiteSpace(section["DisplayName"])
            ? MedskapaAuthenticationDefaults.DefaultDisplayName
            : section["DisplayName"]!;

        services.AddAuthentication()
            .AddOpenIdConnect(
                MedskapaAuthenticationDefaults.AuthenticationScheme,
                displayName,
                options =>
                {
                    options.SignInScheme = IdentityConstants.ExternalScheme;
                    options.Authority = authority;
                    options.ClientId = clientId;

                    var clientSecret = section["ClientSecret"];
                    if (!string.IsNullOrWhiteSpace(clientSecret))
                    {
                        options.ClientSecret = clientSecret;
                    }

                    options.CallbackPath = MedskapaAuthenticationDefaults.CallbackPath;
                    options.ResponseType = OpenIdConnectResponseType.Code;
                    options.ResponseMode = OpenIdConnectResponseMode.Query;
                    options.UsePkce = true;
                    options.SaveTokens = true;

                    options.Scope.Clear();
                    options.Scope.Add("openid");
                    options.Scope.Add("email");
                    options.Scope.Add("memberships");
                });

        return services;
    }
}
