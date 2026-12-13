using ClosedXML.Excel;
using AspNet.Core.ReportForge.Testing;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>Describes a rendered workbook as text, so that someone who cannot open Excel can check it: sheets, sizes and the first cells.</summary>
internal sealed class ExcelFormatSummary(IExcelReportEngine engine) : IReportFormatSummary
{
    private const int MostRows = 30;
    private const int MostColumns = 12;
    private const int MostSheets = 20;
    private const int LongestText = 80;

    public ReportFormat Format => ReportFormat.Excel;

    public async Task<object> DescribeAsync(ReportDescriptor report, string json, string? tenant, CancellationToken cancellationToken)
    {
        // The engine's own limits, slots and timeout apply: this is a render like any other.
        var bytes = await engine.RenderExcelFromJsonAsync(
            report.RelativePath, json, new ExcelRenderOptions { Tenant = tenant }, cancellationToken);
        return await Task.Run(() => Describe(bytes), cancellationToken);
    }

    private static object Describe(byte[] bytes)
    {
        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheets = workbook.Worksheets.Take(MostSheets).Select(sheet =>
        {
            var used = sheet.RangeUsed(XLCellsUsedOptions.AllContents);
            var rows = used is null ? [] : Enumerable.Range(used.FirstRow().RowNumber(), Math.Min(used.RowCount(), MostRows)).Select(row =>
                Enumerable.Range(used.FirstColumn().ColumnNumber(), Math.Min(used.ColumnCount(), MostColumns))
                    .Select(column => Show(sheet.Cell(row, column))).ToList()).ToList();
            return new
            {
                name = sheet.Name,
                hidden = sheet.Visibility != XLWorksheetVisibility.Visible,
                usedRange = used?.RangeAddress.ToStringRelative(),
                rowCount = used?.RowCount() ?? 0,
                columnCount = used?.ColumnCount() ?? 0,
                mergedRanges = sheet.MergedRanges.Count,
                formulas = sheet.CellsUsed(XLCellsUsedOptions.Contents).Count(c => c.HasFormula),
                firstRows = rows,
                shortened = used is not null && (used.RowCount() > MostRows || used.ColumnCount() > MostColumns),
            };
        }).ToList();
        return new { sizeBytes = bytes.Length, sheetCount = workbook.Worksheets.Count, sheets };
    }

    // Formulas are shown as written: they are not calculated here.
    private static string Show(IXLCell cell)
    {
        var text = cell.HasFormula ? "=" + cell.FormulaA1 : cell.GetFormattedString();
        return text.Length > LongestText ? text[..LongestText] + "…" : text;
    }
}
