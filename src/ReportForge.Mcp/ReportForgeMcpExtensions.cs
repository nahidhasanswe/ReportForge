using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using AspNet.Core.ReportForge;
using AspNet.Core.ReportForge.Mcp;
using AspNet.Core.ReportForge.Preview;

namespace Microsoft.Extensions.DependencyInjection
{
    /// <summary>Registers the report tools for AI assistants.</summary>
    public static class ReportForgeMcpServiceCollectionExtensions
    {
        /// <summary>Adds the tools. Map them with <c>MapReportForgeMcp</c>, in Development only.</summary>
        public static IReportForgeBuilder AddReportForgeMcp(this IReportForgeBuilder builder)
        {
            ArgumentNullException.ThrowIfNull(builder);
            builder.Services.AddHttpContextAccessor();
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
        /// Development environment and only to this machine; there is no setting to open it further.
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
            return mcp;
        }
    }
}

namespace AspNet.Core.ReportForge.Mcp
{
    internal static class ReportMcpGuard
    {
        public static readonly object Passed = new();

        // What proxies and tunnels add. Behind one on this machine, every caller would look local. The X-Original-*
        // names are what ASP.NET's forwarded headers middleware leaves; see the studio's filter.
        private static bool CameThroughProxy(IHeaderDictionary headers) =>
            headers.Keys.Any(name => name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase)
                || (name.StartsWith("X-Original-", StringComparison.OrdinalIgnoreCase)
                    && !name.Equals("X-Original-For", StringComparison.OrdinalIgnoreCase)))
            || headers.ContainsKey("Forwarded") || headers.ContainsKey("Via") || headers.ContainsKey("X-Real-IP");

        public static RequestDelegate Wrap(RequestDelegate next) => http =>
        {
            if (!Allowed(http))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return http.Response.WriteAsync("The report tools answer only in Development, to this machine.");
            }
            http.Items[Passed] = true;
            return next(http);
        };

        private static bool Allowed(HttpContext http)
        {
            if (!http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment()) return false;
            if (http.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote)) return false;
            if (CameThroughProxy(http.Request.Headers)) return false;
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
