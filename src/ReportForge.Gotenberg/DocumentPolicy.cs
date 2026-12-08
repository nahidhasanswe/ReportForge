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
    /// Whether a policy can name the host. Chromium ignores names with other characters, such as '_', and anything
    /// else could add a directive of its own.
    /// </summary>
    public static bool CanAllow(string host) => HostName().IsMatch(host);

    [GeneratedRegex(@"\A(?:\s|﻿|<!--.*?-->)*<!doctype[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex LeadingDoctype();

    [GeneratedRegex(@"\A[A-Za-z0-9.-]+\z|\A\[[0-9A-Fa-f:]+\]\z")]
    private static partial Regex HostName();
}
