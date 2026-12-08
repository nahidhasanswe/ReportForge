namespace AspNet.Core.ReportForge;

/// <summary>
/// Placeholders Chromium fills in. They work only in <see cref="PdfRenderOptions.HeaderHtml"/> and
/// <see cref="PdfRenderOptions.FooterHtml"/>. Inside a report use the CSS counters <c>page</c> and <c>pages</c>
/// in <c>@page</c> margin boxes.
/// </summary>
public static class PdfPageFields
{
    /// <summary>The current page number.</summary>
    public const string PageNumber = "<span class=\"pageNumber\"></span>";

    /// <summary>The number of pages.</summary>
    public const string TotalPages = "<span class=\"totalPages\"></span>";
}
