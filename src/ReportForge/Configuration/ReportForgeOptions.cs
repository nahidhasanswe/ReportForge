namespace ReportForge;

/// <summary>Settings for ReportForge.</summary>
public sealed class ReportForgeOptions
{
    /// <summary>
    /// Folder holding the report templates. A relative path is resolved against the application's content root.
    /// Templates are executable C#: only trusted people may write to this folder.
    /// </summary>
    public string ReportsDirectory { get; set; } = "Reports";

    /// <summary>
    /// Check for file changes on a timer instead of relying on operating system events. Needed where events
    /// do not arrive, such as many Docker bind mounts and network shares.
    /// </summary>
    public bool UsePollingWatcher { get; set; }

    /// <summary>How often to check when <see cref="UsePollingWatcher"/> is on.</summary>
    public TimeSpan PollingInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Quiet time after a file event before changes are processed.</summary>
    public TimeSpan WatcherDebounce { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Lets other machines use the preview studio when it has no authorization policy (Development only),
    /// for example when the app runs in a container. Anyone who can reach the app can then use it.
    /// </summary>
    public bool StudioAllowRemoteAccess { get; set; }

    /// <summary>
    /// Lets the preview studio change and create templates and stylesheets. Templates are executable C#, so
    /// anyone who can use the studio can then run code on this machine. Ignored outside Development.
    /// </summary>
    public bool StudioAllowEditing { get; set; }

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
