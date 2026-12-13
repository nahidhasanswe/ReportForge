namespace AspNet.Core.ReportForge.Excel;

/// <summary>The size limits of Excel reports, taken from <see cref="ExcelReportOptions"/> once so that checks cannot drift apart.</summary>
internal sealed record ExcelLimits(
    int MaxRows, long MaxCells, int MaxSheets, long MaxOutputBytes,
    long MaxTemplateBytes, long MaxTemplateUncompressedBytes, int MaxTemplateEntries, int MaxTemplateCompressionRatio,
    long MaxJsonBytes, int MaxJsonDepth, int MaxStreamingRows = 1_000_000, long MaxStreamingUncompressedBytes = 1L << 30)
{
    /// <summary>The most characters one cell can hold in the workbook format.</summary>
    public const int MaxCellText = 32_767;

    public static ExcelLimits From(ExcelReportOptions o) => new(
        o.MaxRows, o.MaxCells, o.MaxSheets, o.MaxOutputBytes,
        o.MaxTemplateBytes, o.MaxTemplateUncompressedBytes, o.MaxTemplateEntries, o.MaxTemplateCompressionRatio,
        o.MaxJsonBytes, o.MaxJsonDepth, o.MaxStreamingRows, o.MaxStreamingUncompressedBytes);

    /// <summary>Throws <see cref="ReportLimitExceededException"/> when <paramref name="observed"/> is over <paramref name="maximum"/>.</summary>
    public static void Enforce(string limit, long observed, long maximum)
    {
        if (observed > maximum) throw new ReportLimitExceededException(limit, observed, maximum);
    }
}
