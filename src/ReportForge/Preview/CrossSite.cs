using Microsoft.AspNetCore.Http;

namespace AspNet.Core.ReportForge.Preview;

/// <summary>
/// Recognises requests made by a page of another site. A permissive CORS policy in the host application lets such
/// a page read answers, so this is checked for reads as well as writes.
/// </summary>
internal static class CrossSite
{
    /// <summary>
    /// True for a page load the user's browser made by following a link or a redirect (for example back from a
    /// sign-in provider). Another site can send the user here but cannot read the page, so it is not an attack.
    /// </summary>
    public static bool IsTopLevelNavigation(HttpRequest request) =>
        HttpMethods.IsGet(request.Method)
        && request.Headers["Sec-Fetch-Mode"].ToString().Equals("navigate", StringComparison.OrdinalIgnoreCase)
        && request.Headers["Sec-Fetch-Dest"].ToString().Equals("document", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True if the browser says the request is from another site, or its Origin is not this server's own.
    /// A request with neither header (a tool, not a browser page) is not cross-site.
    /// </summary>
    // The sign-in endpoints in ReportForge.Authentication keep their own copy of this check: keep them in step.
    public static bool IsCrossSite(HttpRequest request)
    {
        // "none" is the user typing the address or using a bookmark. Anything else but "same-origin" is another page.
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
}
