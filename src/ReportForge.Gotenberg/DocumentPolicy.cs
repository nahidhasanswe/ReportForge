using System.Net;
using System.Text.RegularExpressions;

namespace AspNet.Core.ReportForge.Pdf;

/// <summary>
/// Applies per document what Gotenberg only offers for the whole server: scripts off unless asked for, and no
/// loading from sites outside the allowed ones. The browser enforces it as a Content Security Policy.
/// </summary>
internal static partial class DocumentPolicy
{
    public static string Apply(string html, bool enableJavaScript, IEnumerable<string> allowedHosts)
    {
        var hosts = string.Concat(allowedHosts
            .Where(CanAllow)
            .Select(host => $" http://{host}:* https://{host}:*"));

        // file: is the document's own upload folder; Gotenberg refuses other files.
        var policy = $"default-src file: data: blob: 'unsafe-inline'{hosts}; form-action 'none'; " + (enableJavaScript
            ? $"script-src file: data: blob: 'unsafe-inline' 'unsafe-eval'{hosts}"
            : "script-src 'none'; object-src 'none'; frame-src 'none'; worker-src 'none'");

        var markup = $"<meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"{WebUtility.HtmlEncode(policy)}\">";

        // Before everything the document contains, but after a doctype, which must stay first.
        var doctype = LeadingDoctype().Match(html);
        return html.Insert(doctype.Success ? doctype.Length : 0, markup);
    }

    /// <summary>
    /// The target of the first <c>&lt;meta http-equiv="refresh"&gt;</c> that sends the page anywhere but to an allowed
    /// host, or null if there is none. A Content Security Policy cannot stop a page navigating, so such a document is
    /// refused instead. A refresh without a target only reloads, and one to an allowed host stays within the rules.
    /// Relative targets and those that are not http(s) addresses are refused too.
    /// </summary>
    public static string? ForbiddenRefresh(string html, IEnumerable<string> allowedHosts)
    {
        var allowed = allowedHosts.Where(CanAllow).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (Match tag in MetaTag().Matches(html))
        {
            string? equiv = null, content = null;
            foreach (Match attribute in Attribute().Matches(tag.Value))
            {
                var value = WebUtility.HtmlDecode(attribute.Groups["v"].Value.Trim('"', '\''));
                var name = attribute.Groups["n"].Value;
                if (name.Equals("http-equiv", StringComparison.OrdinalIgnoreCase)) equiv ??= value;
                else if (name.Equals("content", StringComparison.OrdinalIgnoreCase)) content ??= value;
            }
            if (!string.Equals(equiv?.Trim(), "refresh", StringComparison.OrdinalIgnoreCase)) continue;

            var target = RefreshUrl().Match(content ?? "").Groups["u"].Value.Trim().Trim('"', '\'').Trim();
            if (target.Length == 0) continue;
            if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
                && allowed.Contains(uri.Host)) continue;
            return target;
        }
        return null;
    }

    // A tag, whose quoted values may contain '>'.
    [GeneratedRegex("""<meta\b(?:[^>"']|"[^"]*"|'[^']*')*>""", RegexOptions.IgnoreCase)]
    private static partial Regex MetaTag();

    [GeneratedRegex("""(?<n>[^\s"'<>/=]+)\s*=\s*(?<v>"[^"]*"|'[^']*'|[^\s"'>]+)""")]
    private static partial Regex Attribute();

    // "5", "5;url=x", "5; x", "5,x": a delay, a separator, then the address, which may be quoted.
    [GeneratedRegex(@"\A\s*[\d.]*\s*[;,]?\s*(?:url\s*=\s*)?(?<u>.*)\z", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex RefreshUrl();

    /// <summary>
    /// Whether a policy can name the host. Chromium ignores IPv6 addresses and names with other characters, such as
    /// '_', and anything else could add a directive of its own.
    /// </summary>
    public static bool CanAllow(string host) => HostName().IsMatch(host);

    [GeneratedRegex(@"\A(?:\s|﻿|<!--.*?-->)*<!doctype[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex LeadingDoctype();

    [GeneratedRegex(@"\A[A-Za-z0-9.-]+\z")]
    private static partial Regex HostName();
}
