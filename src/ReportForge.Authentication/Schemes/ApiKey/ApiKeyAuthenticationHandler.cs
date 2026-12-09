using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Authentication;

/// <summary>Options for the API key scheme.</summary>
public sealed class ApiKeyAuthenticationOptions : AuthenticationSchemeOptions
{
    /// <summary>The query string parameter read when <see cref="ReportForgeAuthenticationOptions.AllowApiKeyInQueryString"/> is on. Default <c>api_key</c>.</summary>
    public string QueryStringName { get; set; } = "api_key";
}

/// <summary>Authenticates a request by the API key in a header, or in the query string when that is allowed.</summary>
public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<ApiKeyAuthenticationOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IOptionsMonitor<ReportForgeAuthenticationOptions> settings,
    IApiKeyValidator validator) : AuthenticationHandler<ApiKeyAuthenticationOptions>(options, logger, encoder)
{
    /// <summary>The issuer set on every claim this handler creates.</summary>
    public const string Issuer = "ReportForge.ApiKey";

    /// <inheritdoc />
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var config = settings.CurrentValue;
        var values = Request.Headers[config.ApiKeyHeader];
        if (values.Count == 0 && config.AllowApiKeyInQueryString)
            values = Request.Query[Options.QueryStringName];

        if (values.Count == 0 || string.IsNullOrEmpty(values[0])) return AuthenticateResult.NoResult();
        if (values.Count > 1) return AuthenticateResult.Fail("Invalid API key.");

        var result = await validator.ValidateAsync(values[0]!, Context.RequestAborted);
        if (!result.IsValid || result.Name is null) return AuthenticateResult.Fail("Invalid API key.");

        var identity = new ClaimsIdentity(Scheme.Name, ClaimTypes.Name, ClaimTypes.Role);
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, $"apikey:{result.Name}", ClaimValueTypes.String, Issuer));
        identity.AddClaim(new Claim(ClaimTypes.Name, result.Name, ClaimValueTypes.String, Issuer));
        if (result.Tenant is not null)
            identity.AddClaim(new Claim("tenant", result.Tenant, ClaimValueTypes.String, Issuer));
        foreach (var role in result.Roles.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct())
            identity.AddClaim(new Claim(ClaimTypes.Role, role, ClaimValueTypes.String, Issuer));

        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    /// <inheritdoc />
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "ApiKey realm=\"ReportForge\"";
        return Task.CompletedTask;
    }
}
