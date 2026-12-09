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
    /// studio session cookie; <c>DELETE</c> (and <c>POST api/session/logout</c>) signs out. The endpoints allow anonymous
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

    // A request with neither header is a tool, not a browser page.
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
            : Unauthorized(options.Value);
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
            return Unauthorized(options.Value);
        }

        // A copy, so the cookie never shares identities with the scheme that vouched for the credential.
        var copy = new ClaimsPrincipal(principal.Identities.Select(identity => new ClaimsIdentity(
            identity.Claims, identity.AuthenticationType ?? ReportForgeSchemes.Cookie, identity.NameClaimType, identity.RoleClaimType)));
        await authentication.SignInAsync(http, ReportForgeSchemes.Cookie, copy, new AuthenticationProperties { IsPersistent = false });
        logger.LogInformation("Studio sign-in succeeded.");
        // The user, never the credential.
        return Results.Json(Describe(copy, options.Value));
    }

    private static async Task<IResult> SignOutAsync(HttpContext http, IAuthenticationService authentication)
    {
        await authentication.SignOutAsync(http, ReportForgeSchemes.Cookie, null);
        return Results.NoContent();
    }

    private static IResult Unauthorized(ReportForgeAuthenticationOptions options) =>
        Results.Json(new { message = "Sign in required.", apiKeyHeader = options.ApiKeyHeader }, statusCode: StatusCodes.Status401Unauthorized);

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
