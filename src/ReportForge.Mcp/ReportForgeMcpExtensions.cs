using AspNet.Core.ReportForge.Access;
using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using AspNet.Core.ReportForge;
using AspNet.Core.ReportForge.Mcp;
using AspNet.Core.ReportForge.Preview;

namespace Microsoft.Extensions.DependencyInjection
{
    /// <summary>Registers the report tools for AI assistants.</summary>
    public static class ReportForgeMcpServiceCollectionExtensions
    {
        /// <summary>
        /// Adds the tools. Map them with <c>MapReportForgeMcp</c>. They answer in Development only, unless
        /// <see cref="ReportForgeMcpOptions.AllowOutsideDevelopment"/> is set and the endpoint has an authorization policy.
        /// </summary>
        /// <param name="builder">The ReportForge builder.</param>
        /// <param name="configure">Sets the <see cref="ReportForgeMcpOptions"/>.</param>
        public static IReportForgeBuilder AddReportForgeMcp(
            this IReportForgeBuilder builder, Action<ReportForgeMcpOptions>? configure = null)
        {
            ArgumentNullException.ThrowIfNull(builder);
            var options = builder.Services.AddOptions<ReportForgeMcpOptions>();
            if (configure is not null) options.Configure(configure);
            builder.Services.AddHttpContextAccessor();
            // The tools read who is calling; an authentication package may have registered its own accessor.
            builder.Services.TryAddSingleton<IReportUserAccessor, ClaimsReportUserAccessor>();
            builder.Services.AddHostedService<McpEndpointValidator>();
            builder.Services.AddMcpServer().WithHttpTransport(o => o.Stateless = true).WithTools<ReportTools>();
            return builder;
        }
    }
}

namespace Microsoft.AspNetCore.Builder
{
    /// <summary>Maps the report tools for AI assistants.</summary>
    public static class ReportForgeMcpEndpointRouteBuilderExtensions
    {
        /// <summary>
        /// Maps a Streamable HTTP MCP endpoint that can list, render and verify reports. It answers only in the
        /// Development environment and only to this machine, unless <see cref="ReportForgeMcpOptions.AllowOutsideDevelopment"/>
        /// is set and the returned endpoint has an authorization policy (add one with <c>RequireAuthorization</c>).
        /// With that option and no policy, the application fails to start.
        /// </summary>
        public static IEndpointConventionBuilder MapReportForgeMcp(
            this IEndpointRouteBuilder endpoints, string pattern = "/report-mcp")
        {
            ArgumentNullException.ThrowIfNull(endpoints);
            ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
            var mcp = endpoints.MapMcp(pattern);
            // Wraps the handlers themselves: endpoint filters do not apply to this kind of endpoint.
            mcp.Add(endpoint =>
            {
                if (endpoint.RequestDelegate is { } next) endpoint.RequestDelegate = ReportMcpGuard.Wrap(next);
            });
            // Runs when the endpoints are built, after the caller's own conventions such as RequireAuthorization.
            mcp.Finally(endpoint =>
            {
                if (endpoints.ServiceProvider.GetRequiredService<IOptions<ReportForgeMcpOptions>>().Value.AllowOutsideDevelopment
                    && !ReportMcpGuard.HasAuthorization(endpoint.Metadata))
                    throw new InvalidOperationException(
                        "ReportForgeMcpOptions.AllowOutsideDevelopment is set, but the endpoint mapped by MapReportForgeMcp has no "
                        + "authorization policy. Call RequireAuthorization(...) on it, or leave the option off.");
            });
            return mcp;
        }
    }
}

namespace AspNet.Core.ReportForge.Mcp
{
    /// <summary>
    /// With <c>AllowOutsideDevelopment</c>, builds the endpoints at startup so a missing authorization policy
    /// fails then rather than at the first request.
    /// </summary>
    internal sealed class McpEndpointValidator(IOptions<ReportForgeMcpOptions> options, IServiceProvider services) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            if (options.Value.AllowOutsideDevelopment && services.GetService<EndpointDataSource>() is { } source)
                _ = source.Endpoints;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    internal static class ReportMcpGuard
    {
        public static readonly object Passed = new();

        /// <summary>True if the endpoint has a policy; the authorization middleware has then checked the caller.</summary>
        public static bool HasAuthorization(IEnumerable<object> metadata) =>
            metadata.OfType<IAuthorizeData>().Any() && !metadata.OfType<IAllowAnonymous>().Any();

        public static RequestDelegate Wrap(RequestDelegate next) => http =>
        {
            var outside = http.RequestServices.GetRequiredService<IOptions<ReportForgeMcpOptions>>().Value.AllowOutsideDevelopment
                && http.GetEndpoint() is { } endpoint && HasAuthorization(endpoint.Metadata);
            if (outside && http.User.Identity?.IsAuthenticated != true)
            {
                // The policy should have refused already; this is for a policy that lets anonymous callers through.
                http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                http.Response.Headers.WWWAuthenticate = "Bearer";
                return Task.CompletedTask;
            }
            if (!(outside ? AllowedOutside(http) : Allowed(http)))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return http.Response.WriteAsync(outside
                    ? "The report tools need HTTPS, and a browser page may call them only from the same host."
                    : "The report tools answer only in Development, to this machine.");
            }
            http.Items[Passed] = true;
            return next(http);
        };

        // The authorization middleware has decided who may call, so the machine and proxy checks do not apply.
        // What it cannot know: a browser page of another site (DNS rebinding, CSRF with ambient credentials) and
        // a connection in the clear.
        private static bool AllowedOutside(HttpContext http)
        {
            if (!http.Request.IsHttps && !http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment()) return false;
            return !CrossSite.IsCrossSite(http.Request);
        }

        private static bool Allowed(HttpContext http)
        {
            if (!http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment()) return false;
            if (http.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote)) return false;
            if (ProxyHeaders.CameThroughProxy(http.Request.Headers)) return false;
            // The names too: a web page can point its own host name at 127.0.0.1.
            if (!IsLocalName(http.Request.Host.Host)) return false;

            if (CrossSite.IsCrossSite(http.Request)) return false;

            // Assistants send no Origin. A browser does, and only a local page may use this.
            var origin = http.Request.Headers.Origin.ToString();
            return origin.Length == 0
                || (Uri.TryCreate(origin, UriKind.Absolute, out var uri) && IsLocalName(uri.Host)
                    && uri.Authority.Equals(http.Request.Host.Value, StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsLocalName(string host) =>
            host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));
    }
}
