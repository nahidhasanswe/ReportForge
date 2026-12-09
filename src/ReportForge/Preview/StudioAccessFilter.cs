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

    // What proxies and tunnels add to the requests they pass on. ASP.NET's forwarded headers middleware renames what
    // it consumes to X-Original-*. A caller can send those too, so they count as much as the originals. Only
    // X-Original-For does not: the address it replaced is the one checked here, and it is of no use to a caller.
    private static bool CameThroughProxy(IHeaderDictionary headers) =>
        headers.Keys.Any(name => name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase)
            || (name.StartsWith("X-Original-", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("X-Original-For", StringComparison.OrdinalIgnoreCase)))
        || headers.ContainsKey("Forwarded") || headers.ContainsKey("Via") || headers.ContainsKey("X-Real-IP");

    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var metadata = http.GetEndpoint()?.Metadata;
        // With a policy, the authorization middleware has already checked the user.
        var authorized = metadata?.GetMetadata<IAuthorizeData>() is not null && metadata.GetMetadata<IAllowAnonymous>() is null;

        if (!authorized)
        {
            if (!environment.IsDevelopment())
                return Refuse("The report studio needs an authorization policy outside the Development environment.");
            if (!options.Value.StudioAllowRemoteAccess && !IsLocal(http))
                return Refuse("The report studio only accepts requests from this machine unless a policy is set.");
            // A proxy or tunnel on this machine would otherwise make every caller look local.
            if (!options.Value.StudioAllowRemoteAccess && CameThroughProxy(http.Request.Headers))
                return Refuse("The request came through a proxy, so the caller may be on another machine. Set an authorization policy for the report studio.");
            if (options.Value.StudioAllowRemoteAccess && !IsKnownName(http.Request.Host.Host))
                return Refuse("The report studio does not know this host name. Use an IP address or add the name to StudioHostNames.");
        }

        if (!HttpMethods.IsGet(http.Request.Method) && !IsSameSite(http.Request))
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

    private static bool IsSameSite(HttpRequest request)
    {
        if (!request.Headers.ContainsKey(RequestHeader)) return false;

        var origin = request.Headers.Origin.ToString();
        return origin.Length == 0
            || (Uri.TryCreate(origin, UriKind.Absolute, out var uri)
                && uri.Authority.Equals(request.Host.Value, StringComparison.OrdinalIgnoreCase));
    }
}
