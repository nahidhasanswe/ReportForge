namespace AspNet.Core.ReportForge;

/// <summary>The kind of document a report produces.</summary>
public enum ReportFormat
{
    /// <summary>An HTML page. Razor templates and components.</summary>
    Html,

    /// <summary>A PDF, made by printing the HTML.</summary>
    Pdf,

    /// <summary>An Excel workbook (<c>.xlsx</c>), made from an <c>.xlsx</c> template.</summary>
    Excel,
}

/// <summary>Media types and file extensions of <see cref="ReportFormat"/> values.</summary>
public static class ReportFormats
{
    /// <summary>The media type of an <c>.xlsx</c> workbook.</summary>
    public const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>The media type of a document in this format, for a download or the <c>Content-Type</c> header.</summary>
    public static string ContentTypeOf(ReportFormat format) => format switch
    {
        ReportFormat.Html => "text/html; charset=utf-8",
        ReportFormat.Pdf => "application/pdf",
        ReportFormat.Excel => ExcelContentType,
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown report format."),
    };

    /// <summary>The file extension of a document in this format, with its dot.</summary>
    public static string ExtensionOf(ReportFormat format) => format switch
    {
        ReportFormat.Html => ".html",
        ReportFormat.Pdf => ".pdf",
        ReportFormat.Excel => ".xlsx",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown report format."),
    };
}
