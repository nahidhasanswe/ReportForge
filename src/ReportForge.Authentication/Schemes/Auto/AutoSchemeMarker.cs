namespace AspNet.Core.ReportForge.Authentication;

/// <summary>Service-collection marker: the <see cref="ReportForgeSchemes.Auto"/> scheme is already registered.</summary>
internal sealed class AutoSchemeMarker;

/// <summary>Scheme the Auto selector forwards to when no ReportForge scheme exists: nobody signs in, callers get 401.</summary>
internal sealed class DenyAuthenticationHandler(
    Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions> options,
    Microsoft.Extensions.Logging.ILoggerFactory logger,
    System.Text.Encodings.Web.UrlEncoder encoder)
    : Microsoft.AspNetCore.Authentication.AuthenticationHandler<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions>(options, logger, encoder)
{
    internal const string SchemeName = "ReportForge.Deny";

    protected override Task<Microsoft.AspNetCore.Authentication.AuthenticateResult> HandleAuthenticateAsync() =>
        Task.FromResult(Microsoft.AspNetCore.Authentication.AuthenticateResult.NoResult());
}
