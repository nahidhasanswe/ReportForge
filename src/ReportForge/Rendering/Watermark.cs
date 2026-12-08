using System.Globalization;
using System.Net;

namespace AspNet.Core.ReportForge.Rendering;

/// <summary>A diagonal text over every page. Fixed elements repeat on each printed page.</summary>
internal static class Watermark
{
    public static string Inject(string html, string text)
    {
        // A plain rotated element: Chromium repeats this reliably, but not an SVG drawing inside a full-page
        // box. Viewport units follow the paper, from A0 down to a receipt.
        var size = Math.Min(28, 150.0 / text.Length).ToString("0.##", CultureInfo.InvariantCulture);
        var overlay =
            "<div data-reportforge-watermark aria-hidden=\"true\" style=\"position:fixed;top:50%;left:0;width:100%;" +
            "transform:translateY(-50%) rotate(-45deg);z-index:2147483647;pointer-events:none;margin:0;padding:0;" +
            $"border:0;background:none;text-align:center;white-space:nowrap;font:bold {size}vw/1 sans-serif;" +
            $"color:rgba(204,0,0,.18)\">{WebUtility.HtmlEncode(text)}</div>";

        var end = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return end < 0 ? html + overlay : html.Insert(end, overlay);
    }
}
