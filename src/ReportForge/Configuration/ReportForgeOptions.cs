namespace ReportForge;

/// <summary>Settings for ReportForge.</summary>
public sealed class ReportForgeOptions
{
    /// <summary>
    /// Folder holding the report templates. A relative path is resolved against the application's content root.
    /// Templates are executable C#: only trusted people may write to this folder.
    /// </summary>
    public string ReportsDirectory { get; set; } = "Reports";
}
