using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class StreamingFixesTests
{
    private static byte[] Template(Action<IXLWorksheet>? extra = null, int placeholderRow = 2) => Templates.Sheet(ws =>
    {
        ws.Cell("A1").Value = "Name"; ws.Cell("B1").Value = "Price";
        ws.Cell(placeholderRow, 1).Value = "{{Name}}"; ws.Cell(placeholderRow, 2).Value = "{{Price}}";
        extra?.Invoke(ws);
    }, "Export");

    private static ExcelHost Host(Action<ExcelReportOptions>? configure = null, byte[]? template = null)
    {
        var host = new ExcelHost(configure);
        host.Write("Export.xlsx", template ?? Template());
        File.WriteAllText(Path.Combine(host.Root, "Export.xlsx.meta.json"), """{ "mode": "stream" }""");
        return host;
    }

    private static async IAsyncEnumerable<T> Rows<T>(IEnumerable<T> items)
    {
        foreach (var item in items) { await Task.Yield(); yield return item; }
    }

    private static async Task<byte[]> Export<T>(ExcelHost host, IEnumerable<T> rows)
    {
        using var output = new MemoryStream();
        await ((IExcelExportEngine)host.Engine).ExportAsync("Export.xlsx", Rows(rows), output);
        return output.ToArray();
    }

    private static void AssertValid(byte[] workbook)
    {
        using var stream = new MemoryStream(workbook);
        using var document = SpreadsheetDocument.Open(stream, false);
        Assert.Empty(new OpenXmlValidator().Validate(document).Take(3).Select(e => e.Description));
    }

    [Fact]
    public async Task Highly_repetitive_cells_are_stopped_by_the_uncompressed_cap_though_the_file_is_small()
    {
        await using var host = Host(o => o.MaxStreamingUncompressedBytes = 5_000_000);
        var big = new string('a', 30_000);
        using var output = new MemoryStream();

        var error = await Assert.ThrowsAsync<ReportLimitExceededException>(() =>
            ((IExcelExportEngine)host.Engine).ExportAsync("Export.xlsx", Rows(Enumerable.Range(0, 5000).Select(_ => new { Name = big, Price = 1 })), output));

        Assert.Equal("MaxStreamingUncompressedBytes", error.Limit);
    }

    [Fact]
    public async Task The_uncompressed_cap_is_not_in_the_way_of_a_normal_export()
    {
        await using var host = Host();
        AssertValid(await Export(host, Enumerable.Range(0, 3000).Select(i => new { Name = "n" + i, Price = i })));
    }

    [Fact]
    public void The_uncompressed_cap_must_be_positive()
    {
        Assert.NotEmpty(new ExcelReportOptionsValidator().Validate(null, new ExcelReportOptions { MaxStreamingUncompressedBytes = 0 }).Failures ?? []);
    }

    [Fact]
    public async Task A_lone_surrogate_is_refused_naming_the_row_and_column()
    {
        await using var host = Host();
        using var output = new MemoryStream();

        var error = await Assert.ThrowsAsync<ReportModelException>(() =>
            ((IExcelExportEngine)host.Engine).ExportAsync("Export.xlsx", Rows([new { Name = "ok", Price = 1 }, new { Name = "bad\uD800", Price = 2 }]), output));

        Assert.Contains("row 3", error.Message);
        Assert.Contains("column A", error.Message);
    }

    [Fact]
    public async Task A_proper_surrogate_pair_is_written()
    {
        await using var host = Host();
        var bytes = await Export(host, [new { Name = "\U0001F600", Price = 1 }]);
        AssertValid(bytes);
        using var book = Templates.Open(bytes);
        Assert.Equal("\U0001F600", book.Worksheet("Export").Cell("A2").GetString());
    }

    [Fact]
    public async Task The_autofilter_is_carried_over_and_covers_every_row()
    {
        await using var host = Host(template: Template(ws => ws.Range("A1:B2").SetAutoFilter()));

        var bytes = await Export(host, Enumerable.Range(0, 20).Select(i => new { Name = "n" + i, Price = i }));

        AssertValid(bytes);
        using var book = Templates.Open(bytes);
        Assert.Equal("A1:B21", book.Worksheet("Export").AutoFilter.Range.RangeAddress.ToStringRelative());
    }

    [Fact]
    public async Task Empty_rows_between_the_header_and_the_placeholder_row_keep_their_place()
    {
        await using var host = Host(template: Template(placeholderRow: 4));

        var bytes = await Export(host, [new { Name = "first", Price = 1 }]);

        AssertValid(bytes);
        using var book = Templates.Open(bytes);
        Assert.Equal("first", book.Worksheet("Export").Cell("A4").GetString());
        Assert.Equal("Name", book.Worksheet("Export").Cell("A1").GetString());
    }
}
