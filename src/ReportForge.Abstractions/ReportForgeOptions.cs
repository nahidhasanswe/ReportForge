namespace AspNet.Core.ReportForge;

/// <summary>How changed template files are noticed.</summary>
public enum TemplateReloadMode
{
    /// <summary>Watch the folder in the background, so a change takes effect at once.</summary>
    Watch,

    /// <summary>
    /// No background watching: each render checks the time stamps of the files it uses. The report catalog's
    /// change notifications, and so the studio's live reload, still watch while someone is subscribed.
    /// </summary>
    OnDemand,
}

/// <summary>Settings for ReportForge.</summary>
public sealed class ReportForgeOptions
{
    /// <summary>
    /// Folder holding the report templates. A relative path is resolved against the application's content root.
    /// Templates are executable C#: only trusted people may write to this folder.
    /// </summary>
    public string ReportsDirectory { get; set; } = "Reports";

    /// <summary>How changed templates are noticed.</summary>
    public TemplateReloadMode ReloadMode { get; set; } = TemplateReloadMode.Watch;

    /// <summary>Watermark for every render that does not set its own, for example <c>TEST</c> on a staging server.</summary>
    public string? Watermark { get; set; }

    /// <summary>
    /// Puts local stylesheets, images and fonts inside the HTML, so that it can be sent or stored on its own.
    /// Not needed for PDF output with the built-in converter.
    /// </summary>
    public bool InlineLocalAssets { get; set; }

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
    /// The app must be addressed by <c>localhost</c>, an IP address or a name in <see cref="StudioHostNames"/>.
    /// </summary>
    public bool StudioAllowRemoteAccess { get; set; }

    /// <summary>
    /// Host names, such as <c>devbox.local</c>, by which the studio may be reached with
    /// <see cref="StudioAllowRemoteAccess"/>. Other names are refused, so that a website cannot point its own name
    /// at your machine and use the studio through your browser.
    /// </summary>
    public IList<string> StudioHostNames { get; } = new List<string>();

    /// <summary>
    /// Lets the preview studio change and create templates and stylesheets. Templates are executable C#, so
    /// anyone who can use the studio can then run code on this machine. Ignored outside Development.
    /// </summary>
    public bool StudioAllowEditing { get; set; }

    /// <summary>
    /// Folder with the source of your <c>.razor</c> report components, relative to the content root, so that the
    /// studio can edit them too (needs <see cref="StudioAllowEditing"/>). They are compiled into the application:
    /// run it with <c>dotnet watch</c> to see changes without restarting by hand.
    /// </summary>
    public string? StudioComponentsDirectory { get; set; }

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
}
