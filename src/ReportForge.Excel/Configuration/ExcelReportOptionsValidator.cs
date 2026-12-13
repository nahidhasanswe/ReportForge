using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>Rejects Excel settings that cannot work or that remove a safety limit by accident. Runs when the host starts.</summary>
internal sealed class ExcelReportOptionsValidator : IValidateOptions<ExcelReportOptions>
{
    // What the workbook format allows: 1,048,576 rows, one of them for a header.
    internal const int FormatMaxRows = 1_048_575;
    /// <summary>The longest time limit accepted for a render, in options and per call.</summary>
    internal static readonly TimeSpan LongestTimeout = TimeSpan.FromMinutes(30);
    private const long OneGigabyte = 1024L * 1024 * 1024;

    public ValidateOptionsResult Validate(string? name, ExcelReportOptions o)
    {
        var failures = new List<string>();
        void Check(bool ok, string message) { if (!ok) failures.Add(message); }

        Check(o.MaxConcurrentRenders is >= 1 and <= 256, "Excel MaxConcurrentRenders must be between 1 and 256.");
        Check(o.RenderTimeout > TimeSpan.Zero && o.RenderTimeout <= LongestTimeout,
            "Excel RenderTimeout must be positive and at most 30 minutes.");
        Check(o.QueueWaitTimeout > TimeSpan.Zero && o.QueueWaitTimeout <= LongestTimeout,
            "Excel QueueWaitTimeout must be positive and at most 30 minutes.");

        Check(o.MaxRows is >= 1 and <= FormatMaxRows, $"Excel MaxRows must be between 1 and {FormatMaxRows:N0}.");
        Check(o.MaxStreamingRows is >= 1 and <= FormatMaxRows, $"Excel MaxStreamingRows must be between 1 and {FormatMaxRows:N0}.");
        Check(o.MaxStreamingUncompressedBytes > 0, "Excel MaxStreamingUncompressedBytes must be positive.");
        Check(o.MaxCells >= o.MaxRows, "Excel MaxCells must be at least MaxRows.");
        Check(o.MaxCells <= 100_000_000, "Excel MaxCells must be at most 100,000,000.");
        Check(o.MaxSheets is >= 1 and <= 1000, "Excel MaxSheets must be between 1 and 1,000.");

        Check(o.MaxOutputBytes is > 0 and <= OneGigabyte, "Excel MaxOutputBytes must be positive and at most 1 GB.");
        Check(o.MaxTemplateBytes is > 0 and <= OneGigabyte, "Excel MaxTemplateBytes must be positive and at most 1 GB.");
        Check(o.MaxTemplateUncompressedBytes >= o.MaxTemplateBytes && o.MaxTemplateUncompressedBytes <= 4 * OneGigabyte,
            "Excel MaxTemplateUncompressedBytes must be at least MaxTemplateBytes and at most 4 GB.");
        Check(o.MaxTemplateEntries is >= 1 and <= 100_000, "Excel MaxTemplateEntries must be between 1 and 100,000.");
        Check(o.MaxTemplateCompressionRatio is >= 2 and <= 10_000, "Excel MaxTemplateCompressionRatio must be between 2 and 10,000.");
        Check(o.MaxJsonBytes is > 0 and <= OneGigabyte, "Excel MaxJsonBytes must be positive and at most 1 GB.");
        Check(o.MaxJsonDepth is >= 1 and <= 1000, "Excel MaxJsonDepth must be between 1 and 1,000.");
        Check(o.MemoryLoadRejectThreshold is >= 0 and <= 1 && !double.IsNaN(o.MemoryLoadRejectThreshold),
            "Excel MemoryLoadRejectThreshold must be between 0 (off) and 1.");

        Check(Enum.IsDefined(o.DecimalPolicy), "Excel DecimalPolicy is not a known value.");
        Check(Enum.IsDefined(o.DateTimeOffsetPolicy), "Excel DateTimeOffsetPolicy is not a known value.");
        Check(Enum.IsDefined(o.FormulaInjection), "Excel FormulaInjection is not a known value.");

        Check(o.StudioPreviewRows is >= 1 and <= 5_000, "Excel StudioPreviewRows must be between 1 and 5,000.");
        Check(o.StudioPreviewItems is >= 1 and <= 5_000, "Excel StudioPreviewItems must be between 1 and 5,000.");
        Check(o.StudioPreviewMaxBytes is >= 64 * 1024 and <= 10 * 1024 * 1024,
            "Excel StudioPreviewMaxBytes must be between 64 KB and 10 MB.");

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
