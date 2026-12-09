using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;

namespace AspNet.Core.ReportForge.Authentication;

public sealed partial class ReportForgeAuthenticationBuilder
{
    /// <summary>
    /// Adds OpenID Connect sign-in (<see cref="ReportForgeSchemes.OpenIdConnect"/>) for browsers. It signs in to the
    /// <see cref="ReportForgeSchemes.Cookie"/> scheme, so call <see cref="AddCookie"/> as well (in either order); startup
    /// fails if the cookie scheme is missing. Defaults: authorization code flow with PKCE, tokens not saved in the cookie,
    /// claims not remapped. Set <c>Authority</c>, <c>ClientId</c> and, for confidential clients, <c>ClientSecret</c>.
    /// The callback path is the ASP.NET default (<c>/signin-oidc</c>).
    /// </summary>
    public ReportForgeAuthenticationBuilder AddOpenIdConnect(Action<OpenIdConnectOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        Authentication.AddOpenIdConnect(ReportForgeSchemes.OpenIdConnect, options =>
        {
            options.SignInScheme = ReportForgeSchemes.Cookie;
            options.ResponseType = "code";
            options.UsePkce = true;
            options.SaveTokens = false;
            options.MapInboundClaims = false;
            options.GetClaimsFromUserInfoEndpoint = false;
            options.RequireHttpsMetadata = true;
            options.TokenValidationParameters.NameClaimType = "name";
            options.TokenValidationParameters.RoleClaimType = "role";
            configure(options);
        });

        var registry = Registry;
        Services.AddOptions<OpenIdConnectOptions>(ReportForgeSchemes.OpenIdConnect)
            .Validate(options => options.UsePkce || !string.IsNullOrEmpty(options.ClientSecret),
                "OpenID Connect needs PKCE or a client secret.")
            .Validate(options => options.SignInScheme != ReportForgeSchemes.Cookie || registry.Schemes.Contains(ReportForgeSchemes.Cookie),
                $"OpenID Connect signs in to {ReportForgeSchemes.Cookie}: call AddCookie() as well.")
            .ValidateOnStart();

        Registry.Add(ReportForgeSchemes.OpenIdConnect);
        return EnsureAutoScheme();
    }
}
