using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace AspNet.Core.ReportForge.Authentication;

/// <summary>
/// Authenticates <c>Authorization: Basic</c> requests through an <see cref="IBasicCredentialValidator"/>. Refuses
/// requests over plain HTTP unless <see cref="ReportForgeAuthenticationOptions.AllowInsecureBasicAuth"/> is set.
/// Behind a TLS-terminating proxy, enable forwarded headers so <c>Request.IsHttps</c> is true.
/// </summary>
public sealed class BasicAuthenticationHandler : AuthenticationHandler<BasicAuthenticationOptions>
{
    private const int MaxHeaderLength = 4096;

    private readonly IBasicCredentialValidator _validator;
    private readonly IOptionsMonitor<ReportForgeAuthenticationOptions> _reportForge;

    /// <summary>Creates the handler. Called by the authentication system.</summary>
    public BasicAuthenticationHandler(
        IOptionsMonitor<BasicAuthenticationOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IBasicCredentialValidator validator,
        IOptionsMonitor<ReportForgeAuthenticationOptions> reportForge)
        : base(options, logger, encoder)
    {
        _validator = validator;
        _reportForge = reportForge;
    }

    /// <inheritdoc />
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(HeaderNames.Authorization, out var values) || values.Count != 1)
            return AuthenticateResult.NoResult();
        var raw = values[0];
        if (raw is null || raw.Length > MaxHeaderLength || !AuthenticationHeaderValue.TryParse(raw, out var header)
            || !string.Equals(header.Scheme, "Basic", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();

        if (!Request.IsHttps && !_reportForge.CurrentValue.AllowInsecureBasicAuth)
        {
            Logger.LogWarning("Basic authentication refused over plain HTTP. Use HTTPS, or set AllowInsecureBasicAuth for local development.");
            return AuthenticateResult.Fail("Basic authentication requires HTTPS.");
        }

        string userName, password;
        try
        {
            var decoded = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(Convert.FromBase64String(header.Parameter ?? ""));
            var colon = decoded.IndexOf(':');
            if (colon <= 0) return AuthenticateResult.Fail("Invalid credentials.");
            userName = decoded[..colon];
            password = decoded[(colon + 1)..];
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            return AuthenticateResult.Fail("Invalid credentials.");
        }

        var principal = await _validator.ValidateAsync(userName, password, Context.RequestAborted);
        if (principal?.Identity?.IsAuthenticated != true) return AuthenticateResult.Fail("Invalid credentials.");
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }

    /// <inheritdoc />
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        var realm = Options.Realm.Replace("\\", "\\\\").Replace("\"", "\\\"");
        Response.Headers.Append(HeaderNames.WWWAuthenticate, $"Basic realm=\"{realm}\", charset=\"UTF-8\"");
        return Task.CompletedTask;
    }
}
