using AspNet.Core.ReportForge.Access;
using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Preview;

/// <summary>Decides who may use the studio, and rejects cross-site writes.</summary>
internal sealed class StudioAccessFilter(
    IHostEnvironment environment, IOptions<ReportForgeOptions> options, ILogger<StudioAccessFilter> logger) : IEndpointFilter
{
    /// <summary>Browsers do not let another site add this header without a preflight we never approve.</summary>
    internal const string RequestHeader = "X-ReportForge";

    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var metadata = http.GetEndpoint()?.Metadata;
        // With a policy, the authorization middleware has already checked the user.
        var hasPolicy = metadata?.GetMetadata<IAuthorizeData>() is not null;
        var authorized = hasPolicy && metadata!.GetMetadata<IAllowAnonymous>() is null;
        // The static page may load before sign-in, but only when the studio has a policy guarding its API.
        var openShell = hasPolicy && metadata!.GetMetadata<StudioShellMarker>() is not null;

        if (!authorized && !openShell)
        {
            if (!environment.IsDevelopment())
                return Refuse("The report studio needs an authorization policy outside the Development environment.");
            if (!options.Value.StudioAllowRemoteAccess && !IsLocal(http))
                return Refuse("The report studio only accepts requests from this machine unless a policy is set.");
            // A proxy or tunnel on this machine would otherwise make every caller look local.
            if (!options.Value.StudioAllowRemoteAccess && ProxyHeaders.CameThroughProxy(http.Request.Headers))
                return Refuse("The request came through a proxy, so the caller may be on another machine. Set an authorization policy for the report studio.");
            if (options.Value.StudioAllowRemoteAccess && !IsKnownName(http.Request.Host.Host))
                return Refuse("The report studio does not know this host name. Use an IP address or add the name to StudioHostNames.");
        }

        // Reads too: a host application's CORS policy may let another site's page read the answers.
        // A page load by link or redirect (the return from a sign-in provider) cannot be read by the other site.
        if (!CrossSite.IsTopLevelNavigation(http.Request) && CrossSite.IsCrossSite(http.Request))
            return Refuse("Cross-site request rejected.");
        if (!HttpMethods.IsGet(http.Request.Method) && !http.Request.Headers.ContainsKey(RequestHeader))
            return Refuse("Cross-site request rejected.");

        return next(context);
    }

    private ValueTask<object?> Refuse(string reason)
    {
        logger.LogWarning("{Reason}", reason);
        return ValueTask.FromResult<object?>(Results.Text(reason, statusCode: StatusCodes.Status403Forbidden));
    }

    // Checking the Host name too stops a foreign site that resolves its own name to 127.0.0.1.
    private static bool IsLocal(HttpContext http)
    {
        var host = http.Request.Host.Host;
        var localName = IsLocalName(host)
            || (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));
        return localName && http.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote);
    }

    // The same attack works on any address the developer's browser can reach. It needs a name of the attacker's
    // own, so an IP address is safe and a name has to be expected.
    private bool IsKnownName(string host) =>
        IsLocalName(host) || IPAddress.TryParse(host.Trim('[', ']'), out _)
        || options.Value.StudioHostNames.Contains(host, StringComparer.OrdinalIgnoreCase);

    private static bool IsLocalName(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
}
