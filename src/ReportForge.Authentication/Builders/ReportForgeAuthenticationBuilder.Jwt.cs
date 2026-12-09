using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Authentication;

public sealed partial class ReportForgeAuthenticationBuilder
{
    /// <summary>
    /// Adds JWT bearer authentication (<see cref="ReportForgeSchemes.Bearer"/>). Set <c>Authority</c> and
    /// <c>Audience</c>, or fill in <c>TokenValidationParameters</c> (signing key, issuer, audience). Startup fails if
    /// neither is configured or if issuer, audience or lifetime validation is switched off. Claims are not remapped,
    /// so <c>sub</c> and <c>role</c> keep their JWT names.
    /// </summary>
    public ReportForgeAuthenticationBuilder AddJwtBearer(Action<JwtBearerOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        Authentication.AddJwtBearer(ReportForgeSchemes.Bearer, options =>
        {
            options.MapInboundClaims = false;
            options.SaveToken = false;
            options.RequireHttpsMetadata = true;
            var parameters = options.TokenValidationParameters;
            parameters.ClockSkew = TimeSpan.FromMinutes(1);
            parameters.NameClaimType = "sub";
            parameters.RoleClaimType = "role";
            parameters.ValidateIssuer = true;
            parameters.ValidateAudience = true;
            parameters.ValidateLifetime = true;
            parameters.RequireSignedTokens = true;
            configure(options);
        });

        Services.AddSingleton<IValidateOptions<JwtBearerOptions>, JwtBearerSafetyValidator>();
        Services.AddOptions<JwtBearerOptions>(ReportForgeSchemes.Bearer).ValidateOnStart();

        Registry.Add(ReportForgeSchemes.Bearer);
        return EnsureAutoScheme();
    }

    internal static string? JwtProblems(JwtBearerOptions options)
    {
        var p = options.TokenValidationParameters;
        if (!p.ValidateIssuer || !p.ValidateAudience || !p.ValidateLifetime)
            return "ValidateIssuer, ValidateAudience and ValidateLifetime must stay on.";

        var hasMetadata = !string.IsNullOrWhiteSpace(options.Authority) || !string.IsNullOrWhiteSpace(options.MetadataAddress)
            || options.Configuration is not null || options.ConfigurationManager is not null;
        var hasKeys = p.IssuerSigningKey is not null || p.IssuerSigningKeys?.Any() == true
            || p.IssuerSigningKeyResolver is not null || p.SignatureValidator is not null;
        if (!hasMetadata && !hasKeys)
            return "Set Authority (or MetadataAddress), or a signing key in TokenValidationParameters.";

        var hasAudience = !string.IsNullOrWhiteSpace(p.ValidAudience) || p.ValidAudiences?.Any() == true
            || p.AudienceValidator is not null;
        if (!hasAudience) return "Set Audience (or TokenValidationParameters.ValidAudience).";

        var hasIssuer = hasMetadata || !string.IsNullOrWhiteSpace(p.ValidIssuer) || p.ValidIssuers?.Any() == true
            || p.IssuerValidator is not null;
        return hasIssuer ? null : "Set Authority, or TokenValidationParameters.ValidIssuer.";
    }

    private sealed class JwtBearerSafetyValidator : IValidateOptions<JwtBearerOptions>
    {
        public ValidateOptionsResult Validate(string? name, JwtBearerOptions options) =>
            name == ReportForgeSchemes.Bearer && JwtProblems(options) is { } problem
                ? ValidateOptionsResult.Fail($"{ReportForgeSchemes.Bearer}: {problem}")
                : ValidateOptionsResult.Success;
    }
}
