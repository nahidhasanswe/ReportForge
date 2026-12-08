using System.Net;
using System.Text.RegularExpressions;
using AspNet.Core.ReportForge.Rendering;

namespace AspNet.Core.ReportForge.Preview;

/// <summary>
/// Makes report HTML work in the browser the way it does in the PDF: asset URLs point at the studio's
/// asset endpoint, and only the studio and allowed hosts may be loaded.
/// </summary>
internal static partial class PreviewHtml
{
    /// <param name="html">Rendered report.</param>
    /// <param name="assetsBase">URL path of the asset endpoint, ending in '/'.</param>
    /// <param name="reportPath">Normalised template path.</param>
    /// <param name="allowedHosts">Hosts the PDF converter would load from.</param>
    public static string Prepare(string html, string assetsBase, string reportPath, IEnumerable<string> allowedHosts)
    {
        var folder = string.Concat(reportPath.Split('/')[..^1].Select(part => Uri.EscapeDataString(part) + "/"));
        var sources = string.Join(' ', allowedHosts.SelectMany(h => new[] { $"https://{h}", $"http://{h}" }).Prepend("'self' data:"));
        var head =
            $"<meta http-equiv=\"Content-Security-Policy\" content=\"{WebUtility.HtmlEncode(
                $"default-src {sources}; style-src {sources} 'unsafe-inline'; script-src 'none'; object-src 'none'")}\">" +
            $"<base href=\"{WebUtility.HtmlEncode(assetsBase + folder)}\">";

        html = RootRelativeAttribute().Replace(html, m => m.Groups["start"].Value + assetsBase);
        return PrintStyles.InsertAtHeadStart(RewriteCss(html, assetsBase), head);
    }

    /// <summary>Points <c>url(/x)</c> and <c>@import "/x"</c> at the asset endpoint.</summary>
    public static string RewriteCss(string css, string assetsBase) =>
        RootRelativeCss().Replace(css, m => m.Groups["start"].Value + assetsBase);

    // "/x" is root relative; "//host/x" names another host and is left alone.
    [GeneratedRegex(@"(?<start><(?:link|img|script|source|video|audio|image|use|input)\b[^>]*?\s(?:src|href|poster|xlink:href)\s*=\s*[""'])/(?!/)",
        RegexOptions.IgnoreCase)]
    private static partial Regex RootRelativeAttribute();

    [GeneratedRegex(@"(?<start>url\(\s*(?:[""']|&quot;|&#x27;)?|@import\s+[""'])/(?!/)", RegexOptions.IgnoreCase)]
    private static partial Regex RootRelativeCss();
}
