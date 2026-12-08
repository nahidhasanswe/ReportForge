using System.Text.RegularExpressions;

namespace AspNet.Core.ReportForge.Rendering;

/// <summary>Default print CSS. It goes first in the document so report styles override it.</summary>
internal static partial class PrintStyles
{
    private const string Style =
        "<style data-reportforge>" +
        "*{-webkit-print-color-adjust:exact;print-color-adjust:exact}" +
        "thead{display:table-header-group}" +
        "tr,.no-break{break-inside:avoid}" +
        "</style>";

    public static string Inject(string html) => InsertAtHeadStart(html, Style);

    /// <summary>Puts markup where the document's head begins.</summary>
    public static string InsertAtHeadStart(string html, string markup)
    {
        // After <head> if there is one. Otherwise after the doctype or <html>, because anything
        // placed before the doctype switches the browser to quirks mode.
        var match = Head().Match(html);
        if (!match.Success) match = HtmlTag().Match(html);
        if (!match.Success) match = Doctype().Match(html);
        return html.Insert(match.Success ? match.Index + match.Length : 0, markup);
    }

    [GeneratedRegex(@"<head(\s[^>]*)?>", RegexOptions.IgnoreCase)]
    private static partial Regex Head();

    [GeneratedRegex(@"<html(\s[^>]*)?>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"<!doctype[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Doctype();
}
