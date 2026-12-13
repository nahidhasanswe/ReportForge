namespace AspNet.Core.ReportForge.Testing;

/// <summary>Describes what a report of one non-HTML format renders to, in a form that can be read as text. The Excel package adds one.</summary>
internal interface IReportFormatSummary
{
    ReportFormat Format { get; }

    /// <summary>Renders the report under the usual limits and describes the result. The document itself is not returned.</summary>
    Task<object> DescribeAsync(ReportDescriptor report, string json, string? tenant, CancellationToken cancellationToken);
}
