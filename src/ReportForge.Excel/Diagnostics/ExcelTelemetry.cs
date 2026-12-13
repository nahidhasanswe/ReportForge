using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>
/// Traces and metrics of Excel rendering, for OpenTelemetry or <c>dotnet-counters</c>: the source and meter are both named
/// <c>ReportForge.Excel</c>. Only counts, sizes and times are recorded: never report data, tenants or file names.
/// </summary>
public static class ExcelTelemetry
{
    /// <summary>The name of the activity source and of the meter.</summary>
    public const string Name = "ReportForge.Excel";

    internal static readonly ActivitySource Source = new(Name);
    private static readonly Meter Meter = new(Name);

    internal static readonly Histogram<double> RenderMilliseconds =
        Meter.CreateHistogram<double>("reportforge.excel.render.duration", "ms", "Time to render one workbook, including waiting for a free slot.");
    internal static readonly Histogram<double> QueueMilliseconds =
        Meter.CreateHistogram<double>("reportforge.excel.render.queue_wait", "ms", "Time spent waiting for a free render slot.");
    internal static readonly Histogram<long> Rows =
        Meter.CreateHistogram<long>("reportforge.excel.render.rows", "{row}", "Rows in the largest sheet of a rendered workbook.");
    internal static readonly Histogram<long> Cells =
        Meter.CreateHistogram<long>("reportforge.excel.render.cells", "{cell}", "Estimated cells in a rendered workbook.");
    internal static readonly Histogram<long> OutputBytes =
        Meter.CreateHistogram<long>("reportforge.excel.render.output", "By", "Size of a rendered workbook.");
    internal static readonly Counter<long> Renders =
        Meter.CreateCounter<long>("reportforge.excel.renders", "{render}", "Renders, by outcome: ok, busy, limit, timeout, cancelled, rejected or error.");
    internal static readonly Counter<long> TemplateCache =
        Meter.CreateCounter<long>("reportforge.excel.template_cache", "{lookup}", "Template cache lookups, by result: hit or miss.");
}
