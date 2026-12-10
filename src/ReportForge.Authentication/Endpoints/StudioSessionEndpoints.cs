using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Authentication;

/// <summary>
/// The studio sign-in endpoints. The studio page only makes same-origin cookie calls, so other methods (API key,
/// bearer token, basic) sign in here once and use the session cookie afterwards.
/// </summary>
public static class StudioSessionEndpoints
{
    /// <summary>The header a browser page must add to <c>POST</c> and <c>DELETE</c>. Another site cannot add it without a preflight.</summary>
    public const string CsrfHeader = "X-ReportForge";

    private static readonly string[] NotCredentialSchemes =
        [ReportForgeSchemes.Cookie, ReportForgeSchemes.Auto, ReportForgeSchemes.OpenIdConnect];

    /// <summary>
    /// Maps <c>{studioPrefix}/api/session</c>: <c>GET</c> returns the signed-in user or 401; <c>POST</c> exchanges the
    /// credential sent in the request's own headers (<c>Authorization: Bearer|Basic</c> or the API key header) for the
    /// studio session cookie; <c>DELETE</c> (and <c>POST api/session/logout</c>) signs out; <c>GET api/session/challenge</c>
    /// starts a browser sign-in (see <c>provider</c>: <c>oidc</c> or <c>windows</c>). The endpoints allow anonymous
    /// callers, so call this outside any group that requires authorization. Rate limit them in the host.
    /// </summary>
    /// <param name="endpoints">The route builder.</param>
    /// <param name="studioPrefix">The path the studio is mapped at. Default <c>/report-studio</c>.</param>
    /// <returns>The endpoint group, for further conventions such as rate limiting.</returns>
    public static IEndpointConventionBuilder MapStudioSessionEndpoints(
        this IEndpointRouteBuilder endpoints, string studioPrefix = "/report-studio")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(studioPrefix);

        var group = endpoints.MapGroup(studioPrefix.TrimEnd('/') + "/api/session").ExcludeFromDescription().AllowAnonymous();
        group.AddEndpointFilter(RejectCrossSite);

        group.MapGet("/", GetAsync);
        group.MapPost("/", ExchangeAsync);
        group.MapDelete("/", SignOutAsync);
        group.MapPost("/logout", SignOutAsync);
        group.MapGet("/challenge", ChallengeAsync);
        return group;
    }

    private static async ValueTask<object?> RejectCrossSite(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.HttpContext.Request;
        if (IsCrossSite(request)
            || (!HttpMethods.IsGet(request.Method) && !request.Headers.ContainsKey(CsrfHeader)))
            return Results.Json(new { message = "Cross-site request rejected." }, statusCode: StatusCodes.Status403Forbidden);
        return await next(context);
    }

    // A request with neither header is a tool, not a browser page. Keep in step with CrossSite.IsCrossSite in the
    // ReportForge package (not shared: this package does not reference it). Page loads are not exempt here: only
    // same-origin script calls and the challenge link reach these endpoints.
    private static bool IsCrossSite(HttpRequest request)
    {
        var site = request.Headers["Sec-Fetch-Site"].ToString();
        if (site.Length > 0
            && !site.Equals("same-origin", StringComparison.OrdinalIgnoreCase)
            && !site.Equals("none", StringComparison.OrdinalIgnoreCase))
            return true;
        var origin = request.Headers.Origin.ToString();
        return origin.Length > 0
            && !(Uri.TryCreate(origin, UriKind.Absolute, out var uri)
                && uri.Authority.Equals(request.Host.Value, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<IResult> GetAsync(HttpContext http, IOptions<ReportForgeAuthenticationOptions> options)
    {
        var result = await http.RequestServices.GetRequiredService<IAuthenticationService>()
            .AuthenticateAsync(http, ReportForgeSchemes.Cookie);
        return result is { Succeeded: true, Principal: { } principal }
            ? Results.Json(Describe(principal, options.Value))
            : await UnauthorizedAsync(http, options.Value);
    }

    private static async Task<IResult> ExchangeAsync(
        HttpContext http, IOptions<ReportForgeAuthenticationOptions> options, ReportForgeSchemeRegistry registry, ILoggerFactory loggers)
    {
        var logger = loggers.CreateLogger("AspNet.Core.ReportForge.Authentication.StudioSession");
        var authentication = http.RequestServices.GetRequiredService<IAuthenticationService>();

        ClaimsPrincipal? principal = null;
        foreach (var scheme in registry.Schemes.Where(s => !NotCredentialSchemes.Contains(s)))
        {
            try
            {
                var result = await authentication.AuthenticateAsync(http, scheme);
                if (result is { Succeeded: true, Principal.Identity.IsAuthenticated: true })
                {
                    principal = result.Principal;
                    break;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The type only: a message may quote the credential.
                logger.LogWarning("Studio sign-in: scheme {Scheme} failed with {ExceptionType}.", scheme, exception.GetType().Name);
            }
        }

        if (principal is null)
        {
            logger.LogWarning("Studio sign-in refused from {RemoteIp}.", http.Connection.RemoteIpAddress);
            return await UnauthorizedAsync(http, options.Value);
        }

        // A copy, so the cookie never shares identities with the scheme that vouched for the credential.
        var copy = new ClaimsPrincipal(principal.Identities.Select(identity => new ClaimsIdentity(
            identity.Claims, identity.AuthenticationType ?? ReportForgeSchemes.Cookie, identity.NameClaimType, identity.RoleClaimType)));
        await authentication.SignInAsync(http, ReportForgeSchemes.Cookie, copy, new AuthenticationProperties { IsPersistent = false });
        logger.LogInformation("Studio sign-in succeeded.");
        // The user, never the credential.
        return Results.Json(Describe(copy, options.Value));
    }

    /// <summary>The scheme a host registers (for example with <c>AddNegotiate</c>) for Windows sign-in.</summary>
    public const string WindowsScheme = "Negotiate";

    // GET api/session/challenge?provider=oidc|windows&returnUrl=/report-studio/
    // oidc: redirects to the identity provider, which returns to the callback path and signs in to the cookie.
    // windows: the browser answers the Negotiate challenge with its ticket; the cookie is issued from that.
    private static async Task<IResult> ChallengeAsync(
        HttpContext http, string? provider, string? returnUrl, IOptions<ReportForgeAuthenticationOptions> options,
        ReportForgeSchemeRegistry registry, IAuthenticationSchemeProvider schemes, ILoggerFactory loggers)
    {
        var target = IsLocal(returnUrl) ? returnUrl! : http.Request.PathBase + http.Request.Path.Value![..http.Request.Path.Value!.LastIndexOf("/api/session", StringComparison.Ordinal)] + "/";
        var authentication = http.RequestServices.GetRequiredService<IAuthenticationService>();

        if (string.Equals(provider, "oidc", StringComparison.OrdinalIgnoreCase) && registry.Schemes.Contains(ReportForgeSchemes.OpenIdConnect))
        {
            await authentication.ChallengeAsync(http, ReportForgeSchemes.OpenIdConnect, new AuthenticationProperties { RedirectUri = target });
            return Results.Empty;
        }

        if (string.Equals(provider, "windows", StringComparison.OrdinalIgnoreCase) && await schemes.GetSchemeAsync(WindowsScheme) is not null)
        {
            var result = await authentication.AuthenticateAsync(http, WindowsScheme);
            if (result is { Succeeded: true, Principal.Identity.IsAuthenticated: true })
            {
                var copy = new ClaimsPrincipal(result.Principal.Identities.Select(identity => new ClaimsIdentity(
                    identity.Claims, identity.AuthenticationType ?? ReportForgeSchemes.Cookie, identity.NameClaimType, identity.RoleClaimType)));
                await authentication.SignInAsync(http, ReportForgeSchemes.Cookie, copy, new AuthenticationProperties { IsPersistent = false });
                loggers.CreateLogger("AspNet.Core.ReportForge.Authentication.StudioSession").LogInformation("Studio sign-in succeeded (Windows).");
                return Results.LocalRedirect(target);
            }
            await authentication.ChallengeAsync(http, WindowsScheme, null);
            return Results.Empty;
        }

        return Results.Json(new { message = "Unknown or unconfigured provider." }, statusCode: StatusCodes.Status400BadRequest);
    }

    // Only a path on this site, so the endpoint cannot send a signed-in user elsewhere. Control characters are refused:
    // a browser drops a tab or line break, so "/<tab>/host" would become "//host".
    private static bool IsLocal(string? url) =>
        !string.IsNullOrEmpty(url) && url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'))
        && !url.Any(char.IsControl);

    private static async Task<IResult> SignOutAsync(HttpContext http, IAuthenticationService authentication)
    {
        await authentication.SignOutAsync(http, ReportForgeSchemes.Cookie, null);
        return Results.NoContent();
    }

    private static async Task<IResult> UnauthorizedAsync(HttpContext http, ReportForgeAuthenticationOptions options)
    {
        var registry = http.RequestServices.GetRequiredService<ReportForgeSchemeRegistry>();
        var providers = new List<string>();
        if (registry.Schemes.Contains(ReportForgeSchemes.OpenIdConnect)) providers.Add("oidc");
        if (await http.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>().GetSchemeAsync(WindowsScheme) is not null) providers.Add("windows");
        // The credential forms the studio should offer: only the ones whose scheme the host registered.
        var methods = new List<string>();
        if (registry.Schemes.Contains(ReportForgeSchemes.Bearer)) methods.Add("token");
        if (registry.Schemes.Contains(ReportForgeSchemes.ApiKey)) methods.Add("apiKey");
        if (registry.Schemes.Contains(ReportForgeSchemes.Basic)) methods.Add("basic");
        return Results.Json(new { message = "Sign in required.", apiKeyHeader = options.ApiKeyHeader, methods, challenges = providers },
            statusCode: StatusCodes.Status401Unauthorized);
    }

    private static SessionUser Describe(ClaimsPrincipal user, ReportForgeAuthenticationOptions options)
    {
        string? First(IEnumerable<string> types) =>
            types.Select(user.FindFirst).FirstOrDefault(c => c is { Value.Length: > 0 })?.Value;

        return new SessionUser(
            First(options.ClaimTypes.UserId),
            First(options.ClaimTypes.Tenant),
            [.. options.ClaimTypes.Roles.SelectMany(type => user.FindAll(type)).Select(c => c.Value).Where(v => v.Length > 0).Distinct()]);
    }

    private sealed record SessionUser(string? Id, string? Tenant, IReadOnlyList<string> Roles);
}
