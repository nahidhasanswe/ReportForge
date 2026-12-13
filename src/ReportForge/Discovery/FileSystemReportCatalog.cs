using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using AspNet.Core.ReportForge.Rendering;
using AspNet.Core.ReportForge.Security;

namespace AspNet.Core.ReportForge.Discovery;

/// <summary>Registered components, plus the directory read on every call so that it can never be out of date.</summary>
internal sealed partial class FileSystemReportCatalog(
    ReportPathResolver paths, ReportFileWatcher watcher, ComponentReports components, IEnumerable<IReportFileKind> kinds)
    : IReportCatalog
{
    private const int LayoutSearchLines = 50;

    public IReadOnlyList<ReportDescriptor> GetReports()
    {
        if (!Directory.Exists(paths.Root))
            throw new DirectoryNotFoundException($"ReportForge reports directory '{paths.Root}' does not exist.");

        var files = ReportDirectory.Scan(paths.Root);
        string? SampleOf(string report)
        {
            var sample = SamplePathOf(report);
            return files.ContainsKey(sample) && IsInsideRoot(sample) ? sample : null;
        }

        var templates = files.Keys.Select(path => (Path: path, Kind: KindOf(path))).Where(file => file.Kind is not null && IsReport(file.Path))
            .Select(file => new ReportDescriptor(
                file.Path, Path.GetFileNameWithoutExtension(file.Path),
                file.Kind!.Format == ReportFormat.Html ? DeclaredLayout(file.Path) : null, SampleOf(file.Path)) { Format = file.Kind.Format });
        var compiled = components.All.Select(report => new ReportDescriptor(
            report.Key, Path.GetFileNameWithoutExtension(report.Key),
            report.Value.GetCustomAttribute<LayoutAttribute>()?.LayoutType.Name, SampleOf(report.Key)));
        return templates.Concat(compiled).OrderBy(r => r.RelativePath, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Whether <see cref="GetReports"/> lists this exact path, without reading the directory or any template: for
    /// callers that check a name from a request.
    /// </summary>
    internal bool Contains(string relativePath)
    {
        if (components.Find(relativePath) is not null) return true;
        try
        {
            if (KindOf(relativePath) is null
                || paths.Resolve(relativePath) != relativePath
                || relativePath.Split('/').Any(part => part.StartsWith('_') || part.StartsWith('.'))
                || paths.AsOnDisk(relativePath) != relativePath)
                return false;

            // The scan does not enter linked folders.
            var folder = Path.GetDirectoryName(Path.Combine(paths.Root, relativePath));
            for (; folder is not null && folder.Length > paths.Root.Length; folder = Path.GetDirectoryName(folder))
                if (new DirectoryInfo(folder).LinkTarget is not null) return false;

            var file = new FileInfo(Path.Combine(paths.Root, relativePath));
            return file.Exists && (file.LinkTarget is null || file.ResolveLinkTarget(returnFinalTarget: true) is FileInfo { Exists: true });
        }
        catch (Exception ex) when (ex is ReportPathException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Where a report's sample data lives: beside it, whatever kind it is.</summary>
    internal static string SamplePathOf(string reportPath) => reportPath[..reportPath.LastIndexOf('.')] + ".sample.json";

    public IAsyncEnumerable<ReportChangeSet> WatchAsync(CancellationToken cancellationToken = default) =>
        watcher.SubscribeAsync(cancellationToken);

    // The first kind whose extension the path has and whose own rules accept the file.
    private IReportFileKind? KindOf(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        return kinds.FirstOrDefault(kind =>
            path.EndsWith(kind.Extension, StringComparison.OrdinalIgnoreCase) && kind.IsReportFile(name));
    }

    private bool IsReport(string path) =>
        !path.Split('/').Any(part => part.StartsWith('_'))
        && IsInsideRoot(path);

    // A linked file can point elsewhere; list only what the engine would accept.
    private bool IsInsideRoot(string path)
    {
        try
        {
            paths.Resolve(path);
            return true;
        }
        catch (ReportPathException)
        {
            return false;
        }
    }

    private string? DeclaredLayout(string path)
    {
        try
        {
            var head = string.Join('\n', File.ReadLines(Path.Combine(paths.Root, path)).Take(LayoutSearchLines));
            var match = LayoutAssignment().Match(RazorComment().Replace(head, ""));
            return match.Success ? match.Groups["layout"].Value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex RazorComment();

    [GeneratedRegex(@"\bLayout\s*=\s*""(?<layout>[^""\r\n]+)""")]
    private static partial Regex LayoutAssignment();
}
