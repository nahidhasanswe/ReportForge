namespace ReportForge;

/// <summary>Settings for ReportForge.</summary>
public sealed class ReportForgeOptions
{
    /// <summary>
    /// Folder holding the report templates. A relative path is resolved against the application's content root.
    /// Templates are executable C#: only trusted people may write to this folder.
    /// </summary>
    public string ReportsDirectory { get; set; } = "Reports";

    /// <summary>Paper format used when neither the template's CSS nor the call specifies one.</summary>
    public string DefaultPdfFormat { get; set; } = "A4";

    /// <summary>PDFs produced at the same time; further requests wait.</summary>
    public int MaxConcurrentPdfRenders { get; set; } = 4;

    /// <summary>Time allowed for one PDF, not counting time spent waiting for a free slot.</summary>
    public TimeSpan PdfTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Adds default print styles (exact colours, repeating table headers, unsplit rows) to PDFs.</summary>
    public bool InjectPrintStyles { get; set; } = true;

    /// <summary>
    /// Host names reports may load resources from over HTTP(S), for example a font CDN. All others are blocked,
    /// including redirect targets that are not listed.
    /// </summary>
    public ISet<string> AllowedHosts { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Extra command line arguments for Chromium.</summary>
    public IList<string> BrowserArguments { get; } = [];
}
