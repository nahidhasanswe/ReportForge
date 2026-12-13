namespace AspNet.Core.ReportForge.Discovery;

/// <summary>
/// A kind of file the catalog lists as a report. The catalog applies the rules every kind shares (nothing in a folder
/// or file starting with '_' or '.', nothing outside the reports directory, nothing a link leads out with); a kind
/// adds its extension and any rule of its own.
/// </summary>
internal interface IReportFileKind
{
    /// <summary>The extension with its dot, for example <c>.cshtml</c>. Compared without regard to letter case.</summary>
    string Extension { get; }

    /// <summary>What a report of this kind renders to.</summary>
    ReportFormat Format { get; }

    /// <summary>Whether a file with this kind's extension is a report, for rules of the kind's own: for example, editors' lock files.</summary>
    /// <param name="fileName">The file name, without its folder.</param>
    bool IsReportFile(string fileName);
}

/// <summary>Razor templates.</summary>
internal sealed class RazorReportFileKind : IReportFileKind
{
    public string Extension => ".cshtml";
    public ReportFormat Format => ReportFormat.Html;
    public bool IsReportFile(string fileName) => true;
}
