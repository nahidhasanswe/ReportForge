using AspNet.Core.ReportForge.Discovery;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>Excel templates in the report catalog.</summary>
internal sealed class ExcelReportFileKind : IReportFileKind
{
    public string Extension => ".xlsx";
    public ReportFormat Format => ReportFormat.Excel;

    // Excel keeps a "~$Name.xlsx" file beside a workbook that is open: a lock marker, not a report.
    public bool IsReportFile(string fileName) => !fileName.StartsWith("~$", StringComparison.Ordinal);
}
