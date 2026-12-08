using System.Text.RegularExpressions;
using ReportForge.Security;

namespace ReportForge.Discovery;

/// <summary>Reads the directory on every call, so it can never be out of date.</summary>
internal sealed partial class FileSystemReportCatalog(ReportPathResolver paths, ReportFileWatcher watcher) : IReportCatalog
{
    private const int LayoutSearchLines = 50;
    private const string TemplateExtension = ".cshtml";
    private const string SampleSuffix = ".sample.json";

    public IReadOnlyList<ReportDescriptor> GetReports()
    {
        if (!Directory.Exists(paths.Root))
            throw new DirectoryNotFoundException($"ReportForge reports directory '{paths.Root}' does not exist.");

        var files = ReportDirectory.Scan(paths.Root);
        return files.Keys
            .Where(IsReport)
            .Order(StringComparer.Ordinal)
            .Select(path =>
            {
                var sample = path[..^TemplateExtension.Length] + SampleSuffix;
                return new ReportDescriptor(
                    path,
                    Path.GetFileNameWithoutExtension(path),
                    DeclaredLayout(path),
                    files.ContainsKey(sample) && IsInsideRoot(sample) ? sample : null);
            })
            .ToList();
    }

    public IAsyncEnumerable<ReportChangeSet> WatchAsync(CancellationToken cancellationToken = default) =>
        watcher.SubscribeAsync(cancellationToken);

    private bool IsReport(string path) =>
        path.EndsWith(TemplateExtension, StringComparison.OrdinalIgnoreCase)
        && !path.Split('/').Any(part => part.StartsWith('_'))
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
