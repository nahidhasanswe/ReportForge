using Microsoft.AspNetCore.Http;

namespace AspNet.Core.ReportForge.Access;

/// <summary>Detects requests that came through a proxy or tunnel.</summary>
internal static class ProxyHeaders
{
    // What proxies and tunnels add. Behind one on this machine, every caller would look local. ASP.NET's forwarded
    // headers middleware moves what it consumes to X-Original-*. A caller can send those too, so they count as much
    // as the originals. Only X-Original-For does not: the address it replaced is the one checked, and a caller gains
    // nothing by sending it.
    public static bool CameThroughProxy(IHeaderDictionary headers) =>
        headers.Keys.Any(name => name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase)
            || (name.StartsWith("X-Original-", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("X-Original-For", StringComparison.OrdinalIgnoreCase)))
        || headers.ContainsKey("Forwarded") || headers.ContainsKey("Via") || headers.ContainsKey("X-Real-IP");
}
