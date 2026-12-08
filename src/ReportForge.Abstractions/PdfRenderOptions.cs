namespace AspNet.Core.ReportForge;

/// <summary>Page margins as CSS lengths, for example <c>"15mm"</c>.</summary>
public sealed record PdfMargins(string Top, string Right, string Bottom, string Left)
{
    /// <summary>The same margin on every side.</summary>
    public static PdfMargins All(string value) => new(value, value, value, value);
}

/// <summary>
/// Settings for one PDF. A page size or margin set by the template's CSS <c>@page</c> rule wins over these.
/// </summary>
public sealed record PdfRenderOptions : RenderOptions
{
    /// <summary>Paper format such as <c>A4</c> or <c>Letter</c>. Defaults to <see cref="ReportForgeOptions.DefaultPdfFormat"/>.</summary>
    public string? PageFormat { get; init; }

    /// <summary>Landscape orientation.</summary>
    public bool Landscape { get; init; }

    /// <summary>Page margins.</summary>
    public PdfMargins? Margins { get; init; }

    /// <summary>
    /// HTML repeated at the top of every page. Elements with class <c>pageNumber</c>, <c>totalPages</c>,
    /// <c>date</c> or <c>title</c> are filled in. It needs its own inline styles (including a font size),
    /// cannot load report assets, and is drawn inside the top margin.
    /// </summary>
    public string? HeaderHtml { get; init; }

    /// <summary>HTML repeated at the bottom of every page. Same rules as <see cref="HeaderHtml"/>.</summary>
    public string? FooterHtml { get; init; }

    /// <summary>Runs scripts in the report, for example chart libraries. Off by default.</summary>
    public bool EnableJavaScript { get; init; }

    /// <summary>Waits for an element matching this CSS selector before printing, for content built by scripts.</summary>
    public string? WaitForSelector { get; init; }

    /// <summary>Time allowed for printing this document instead of <see cref="ReportForgeOptions.PdfTimeout"/>.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>
    /// Archival format such as <c>PDF/A-2b</c> or <c>PDF/A-3b</c>. Only the Gotenberg converter produces it; others
    /// fail instead of ignoring it. Documents asking for it cannot be merged.
    /// </summary>
    public string? PdfA { get; init; }
}
