namespace AspNet.Core.ReportForge.Rendering;

/// <summary>One registered component report.</summary>
internal sealed record ComponentReport(string Path, Type Component);

/// <summary>All registered component reports, by path.</summary>
internal sealed class ComponentReports
{
    private readonly Dictionary<string, Type> _byPath = new(StringComparer.Ordinal);

    public ComponentReports(IEnumerable<ComponentReport> reports)
    {
        foreach (var report in reports)
        {
            if (!_byPath.TryAdd(report.Path, report.Component) && _byPath[report.Path] != report.Component)
                throw new InvalidOperationException($"Two components are registered as '{report.Path}'.");
        }
    }

    public IEnumerable<KeyValuePair<string, Type>> All => _byPath;

    public Type? Find(string path) => _byPath.GetValueOrDefault(path);
}
