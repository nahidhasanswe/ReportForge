using System.Data;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class ExportTests
{
    private static byte[] ExportTemplate() => Templates.Sheet(ws =>
    {
        ws.Cell("A1").Value = "Name"; ws.Cell("B1").Value = "Price"; ws.Cell("C1").Value = "When";
        ws.Range("A1:C1").Style.Font.Bold = true;
        ws.Range("A1:C1").Style.Fill.BackgroundColor = XLColor.LightBlue;
        ws.Column(1).Width = 30;
        ws.SheetView.FreezeRows(1);
        ws.Cell("A2").Value = "{{Name}}"; ws.Cell("B2").Value = "{{Price:#,##0.00}}"; ws.Cell("C2").Value = "{{When}}";
        ws.Cell("B2").Style.Font.FontColor = XLColor.DarkGreen;
    }, "Export");

    private static ExcelHost Host(Action<ExcelReportOptions>? configure = null, byte[]? template = null, string meta = """{ "mode": "stream" }""")
    {
        var host = new ExcelHost(configure);
        host.Write("Export.xlsx", template ?? ExportTemplate());
        if (meta.Length > 0) File.WriteAllText(Path.Combine(host.Root, "Export.xlsx.meta.json"), meta);
        return host;
    }

    private static async IAsyncEnumerable<T> Rows<T>(IEnumerable<T> items)
    {
        foreach (var item in items) { await Task.Yield(); yield return item; }
    }

    private static async Task<byte[]> Export<T>(ExcelHost host, IEnumerable<T> rows, ExcelRenderOptions? options = null)
    {
        using var output = new MemoryStream();
        await ((IExcelExportEngine)host.Engine).ExportAsync("Export.xlsx", Rows(rows), output, options);
        return output.ToArray();
    }

    private static IExcelExportEngine Exporter(ExcelHost host) => (IExcelExportEngine)host.Engine;

    private static void AssertValid(byte[] workbook)
    {
        using var stream = new MemoryStream(workbook);
        using var document = SpreadsheetDocument.Open(stream, false);
        Assert.Empty(new OpenXmlValidator().Validate(document).Take(3).Select(e => e.Description));
    }

    [Fact]
    public async Task Rows_become_a_valid_workbook_with_the_templates_header_styles_and_formats()
    {
        await using var host = Host();

        var bytes = await Export(host, [
            new { Name = "Pen", Price = 1.5m, When = new DateTime(2026, 12, 13) },
            new { Name = "Ink", Price = 1234.5m, When = new DateTime(2026, 1, 2, 3, 4, 5) },
        ]);

        AssertValid(bytes);
        using var book = Templates.Open(bytes);
        var ws = book.Worksheet("Export");
        Assert.Equal(["Name", "Price", "When"], new[] { ws.Cell("A1").GetString(), ws.Cell("B1").GetString(), ws.Cell("C1").GetString() });
        Assert.True(ws.Cell("A1").Style.Font.Bold);
        Assert.Equal(XLColor.LightBlue.Color.ToArgb(), ws.Cell("A1").Style.Fill.BackgroundColor.Color.ToArgb());
        Assert.Equal(30, ws.Column(1).Width, 1);
        Assert.Equal(1, ws.SheetView.SplitRow);
        Assert.Equal("Pen", ws.Cell("A2").GetString());
        Assert.Equal(1234.5, ws.Cell("B3").GetDouble());
        Assert.Equal("#,##0.00", ws.Cell("B3").Style.NumberFormat.Format);
        Assert.Equal(XLColor.DarkGreen.Color.ToArgb(), ws.Cell("B3").Style.Font.FontColor.Color.ToArgb());     // the column's own style
        Assert.Equal(new DateTime(2026, 12, 13), ws.Cell("C2").GetDateTime());
        Assert.Equal("yyyy-mm-dd", ws.Cell("C2").Style.NumberFormat.Format);
        Assert.Equal("yyyy-mm-dd hh:mm:ss", ws.Cell("C3").Style.NumberFormat.Format);
        Assert.Equal(3, ws.LastRowUsed()!.RowNumber());
    }

    [Fact]
    public async Task An_export_with_no_rows_is_the_header_alone()
    {
        await using var host = Host();

        var bytes = await Export(host, Array.Empty<object>());

        AssertValid(bytes);
        using var book = Templates.Open(bytes);
        Assert.Equal(1, book.Worksheet("Export").LastRowUsed()!.RowNumber());
    }

    [Theory]
    [InlineData("=1+1")]
    [InlineData("+cmd|' /C calc'!A0")]
    [InlineData("-2+3")]
    [InlineData("@SUM(A1:A2)")]
    [InlineData("=HYPERLINK(\"http://evil\",\"x\")")]
    [InlineData("\t=1+1")]
    [InlineData("a_x and _x and x_ and _x00_ and _")]
    [InlineData("tab\there")]
    [InlineData("two\nlines")]
    [InlineData("😀 emoji and ünïcode")]
    [InlineData("  leading and trailing  ")]
    [InlineData("<b>&amp;</b>")]
    public async Task Text_is_always_text_and_comes_back_as_it_went_in(string value)
    {
        await using var host = Host();

        var bytes = await Export(host, [new { Name = value, Price = 1m, When = new DateTime(2026, 1, 1) }]);

        AssertValid(bytes);
        using var book = Templates.Open(bytes);
        var cell = book.Worksheet("Export").Cell("A2");
        Assert.Equal(XLDataType.Text, cell.DataType);
        Assert.False(cell.HasFormula);
        Assert.Equal(value, cell.GetString());
        if ("=+-@\t\n".Contains(value[0])) Assert.True(cell.Style.IncludeQuotePrefix);
    }

    [Fact]
    public async Task A_line_break_in_text_is_written_the_same_on_every_platform()
    {
        await using var host = Host();

        var bytes = await Export(host, [new { Name = "two\nlines", Price = 1m, When = new DateTime(2026, 1, 1) }]);

        // The XML writer must not turn \n into the platform's line ending (\r\n on Windows): the file is the same everywhere.
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(bytes));
        using var sheet = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var xml = await sheet.ReadToEndAsync();
        Assert.DoesNotContain('\r', xml);
        Assert.Contains("two\nlines", xml);
    }

    [Fact]
    public async Task Characters_xml_cannot_hold_are_kept_apart_from_the_document()
    {
        await using var host = Host();

        // (a lone surrogate used to become U+FFFD here; it is now refused, see StreamingFixesTests)
        var bytes = await Export(host, [new { Name = "a\u0001b\U0001F600c", Price = 1m, When = new DateTime(2026, 1, 1) }]);

        AssertValid(bytes);
        // As Excel writes a control character, and reads it back; the library that reads the file here does not decode it for inline text.
        Assert.Equal("a_x0001_b\U0001F600c", RawText(bytes, "A2"));
    }

    [Fact]
    public async Task Text_that_looks_like_an_escape_is_protected_from_being_read_as_one()
    {
        await using var host = Host();

        var bytes = await Export(host, [new { Name = "_x0041_ is not A", Price = 1m, When = new DateTime(2026, 1, 1) }]);

        AssertValid(bytes);
        Assert.Equal("_x005F_x0041_ is not A", RawText(bytes, "A2"));       // read back as _x0041_ is not A
    }

    private static string RawText(byte[] workbook, string reference)
    {
        using var stream = new MemoryStream(workbook);
        using var document = SpreadsheetDocument.Open(stream, false);
        return document.WorkbookPart!.WorksheetParts.Single().Worksheet.Descendants<DocumentFormat.OpenXml.Spreadsheet.Cell>()
            .Single(c => c.CellReference == reference).InlineString!.InnerText;
    }

    [Fact]
    public async Task Text_beyond_the_cell_limit_is_refused_naming_the_place_not_the_value()
    {
        await using var host = Host();

        var error = await Assert.ThrowsAsync<ReportLimitExceededException>(() =>
            Export(host, [new { Name = new string('x', 40_000), Price = 1m, When = new DateTime(2026, 1, 1) }]));

        Assert.Contains("row 2, column A", error.Message);
        Assert.DoesNotContain("xxxx", error.Message);
    }

    // The two engines must agree on how a value is written: this is what keeps the streaming rules from drifting.
    public static TheoryData<string, object> Corpus => new()
    {
        { "int", 42 }, { "negative", -7 }, { "long", 123456789012L }, { "huge long", 9_007_199_254_740_993L },
        { "decimal exact", 12.34m }, { "decimal inexact", 0.1234567890123456789m }, { "double", 1.5 }, { "float", 0.1f },
        { "true", true }, { "false", false }, { "date", new DateTime(2026, 12, 13) }, { "datetime", new DateTime(2026, 12, 13, 14, 15, 16) },
        { "old date", new DateTime(1850, 1, 1) }, { "date only", new DateOnly(2026, 5, 6) }, { "time only", new TimeOnly(13, 14, 15) },
        { "timespan", TimeSpan.FromHours(30) }, { "offset", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(5)) },
        { "guid", Guid.Parse("11111111-2222-3333-4444-555555555555") }, { "text", "plain" }, { "formula-like", "=A1" },
    };

    [Theory]
    [MemberData(nameof(Corpus))]
    public async Task Values_are_written_as_the_document_engine_writes_them(string name, object value)
    {
        _ = name;
        var template = Templates.Sheet(ws =>
        {
            ws.Cell("A1").Value = "V";
            ws.Cell("A2").Value = "{{V}}";
        }, "Export");
        await using var host = Host(template: template);
        host.Write("Doc.xlsx", Templates.Sheet(ws => { ws.Cell("A1").Value = "V"; ws.Cell("A2").Value = "{{#Rows}}"; ws.Cell("A3").Value = "{{Rows.V}}"; ws.Cell("A4").Value = "{{/Rows}}"; }, "Export"));

        var streamed = Templates.Open(await Export(host, [new Dictionary<string, object?> { ["V"] = value }])).Worksheet("Export").Cell("A2");
        var rendered = Templates.Open(await host.Engine.RenderExcelAsync("Doc.xlsx",
            new Dictionary<string, object?> { ["Rows"] = new[] { new Dictionary<string, object?> { ["V"] = value } } })).Worksheet("Export").Cell("A2");

        Assert.Equal(rendered.DataType, streamed.DataType);
        Assert.Equal(rendered.GetString(), streamed.GetString());
        Assert.Equal(rendered.Style.NumberFormat.Format, streamed.Style.NumberFormat.Format);
        Assert.Equal(rendered.Style.IncludeQuotePrefix, streamed.Style.IncludeQuotePrefix);
    }

    // ---- limits, failure and cancellation -----------------------------------------------------------------------------

    [Fact]
    public async Task More_rows_than_the_limit_is_refused_and_nothing_reaches_the_destination()
    {
        await using var host = Host(o => o.MaxStreamingRows = 5);
        using var output = new MemoryStream();

        var error = await Assert.ThrowsAsync<ReportLimitExceededException>(() =>
            Exporter(host).ExportAsync("Export.xlsx", Rows(Enumerable.Range(0, 10).Select(i => new { Name = "n" + i, Price = 1m, When = new DateTime(2026, 1, 1) })), output));

        Assert.Equal("MaxStreamingRows", error.Limit);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task A_workbook_over_the_size_limit_is_stopped_while_it_is_being_made()
    {
        await using var host = Host(o => o.MaxOutputBytes = 64 * 1024);
        var random = new Random(1);
        string Noise() => Convert.ToBase64String(Enumerable.Range(0, 300).Select(_ => (byte)random.Next(256)).ToArray());
        var seen = 0;
        IEnumerable<object> Many()
        {
            for (var i = 0; i < 200_000; i++) { seen++; yield return new { Name = Noise(), Price = 1m, When = new DateTime(2026, 1, 1) }; }
        }
        using var output = new MemoryStream();

        var error = await Assert.ThrowsAsync<ReportLimitExceededException>(() => Exporter(host).ExportAsync("Export.xlsx", Rows(Many()), output));

        Assert.Equal("MaxOutputBytes", error.Limit);
        Assert.True(seen < 20_000, $"the source was read {seen} times");     // stopped early, not after reading everything
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task Cancelling_stops_reading_the_source_and_frees_the_slot()
    {
        await using var host = Host(o => o.MaxConcurrentRenders = 1);
        using var cancel = new CancellationTokenSource();
        var read = 0;
        async IAsyncEnumerable<object> Endless([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (++read == 50) cancel.Cancel();
                await Task.Yield();
                yield return new { Name = "n", Price = 1m, When = new DateTime(2026, 1, 1) };
            }
        }
        using var output = new MemoryStream();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Exporter(host).ExportAsync("Export.xlsx", Endless(), output, null, cancel.Token));

        Assert.Equal(0, output.Length);
        Assert.True(read < 500);
        Assert.NotEmpty(await Export(host, [new { Name = "after", Price = 1m, When = new DateTime(2026, 1, 1) }]));     // the only slot is free again
    }

    [Fact]
    public async Task A_timeout_stops_a_source_that_never_ends()
    {
        await using var host = Host();
        async IAsyncEnumerable<object> Slow([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            while (true) { await Task.Delay(20, ct); yield return new { Name = "n", Price = 1m, When = new DateTime(2026, 1, 1) }; }
        }
        using var output = new MemoryStream();

        var error = await Assert.ThrowsAsync<ReportExcelException>(() =>
            Exporter(host).ExportAsync("Export.xlsx", Slow(), output, new ExcelRenderOptions { Timeout = TimeSpan.FromMilliseconds(300) }));

        Assert.Contains("longer than", error.Message);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task A_row_without_a_value_the_template_reads_fails_without_showing_data()
    {
        await using var host = Host();

        var error = await Assert.ThrowsAsync<ReportModelException>(() => Export(host, [new { Name = "SECRET-VALUE", When = new DateTime(2026, 1, 1) }]));

        Assert.Contains("'Price'", error.Message);
        Assert.Contains("Row 2", error.Message);
        Assert.DoesNotContain("SECRET-VALUE", error.Message);
    }

    [Fact]
    public async Task A_value_that_cannot_be_written_names_its_place_and_type_only()
    {
        await using var host = Host();

        var error = await Assert.ThrowsAsync<ReportModelException>(() =>
            Export(host, [new { Name = new object(), Price = 1m, When = new DateTime(2026, 1, 1) }]));

        Assert.Contains("row 2, column A", error.Message);
        Assert.Contains("Object", error.Message);
    }

    // ---- the template and its mode ------------------------------------------------------------------------------------

    [Fact]
    public async Task A_template_without_the_stream_mode_is_not_an_export_and_a_streaming_one_is_not_a_document()
    {
        await using var plain = Host(meta: "");
        await using var streaming = Host();
        streaming.Write("Doc.xlsx", Templates.Sheet(ws => ws.Cell("A1").Value = "x"));

        var notMarked = await Assert.ThrowsAsync<ReportTemplateException>(() => Export(plain, [new { Name = "a", Price = 1m, When = new DateTime(2026, 1, 1) }]));
        var asDocument = await Assert.ThrowsAsync<ReportTemplateException>(() => streaming.Engine.RenderExcelAsync("Export.xlsx", new { }));

        Assert.Contains("meta.json", notMarked.Message);
        Assert.Contains("ExportAsync", asDocument.Message);
    }

    [Theory]
    [InlineData("""{ "mode": "fast" }""")]
    [InlineData("""{ "mode": 5 }""")]
    [InlineData("[1]")]
    [InlineData("not json")]
    public async Task A_meta_file_that_is_not_valid_is_refused(string meta)
    {
        await using var host = Host(meta: meta);

        await Assert.ThrowsAsync<ReportTemplateException>(() => Export(host, [new { Name = "a", Price = 1m, When = new DateTime(2026, 1, 1) }]));
    }

    [Fact]
    public async Task Document_mode_in_the_meta_file_keeps_the_template_a_document()
    {
        await using var host = Host(meta: """{ "mode": "document" }""");

        await Assert.ThrowsAsync<ReportTemplateException>(() => Export(host, [new { Name = "a", Price = 1m, When = new DateTime(2026, 1, 1) }]));
    }

    [Fact]
    public async Task Templates_that_do_not_fit_the_export_shape_say_why()
    {
        async Task<string> Problem(Action<IXLWorksheet> build, Action<XLWorkbook>? workbook = null)
        {
            await using var host = Host(template: Templates.Sheet(build, "Export"));
            return (await Assert.ThrowsAsync<ReportTemplateException>(() => Export(host, [new { Name = "a" }]))).Message;
        }

        var shapes = new (string Expected, Action<IXLWorksheet> Build)[]
        {
            ("row of placeholders", ws => ws.Cell("A1").Value = "just a header"),
            ("nothing below", ws => { ws.Cell("A1").Value = "{{Name}}"; ws.Cell("A3").Value = "Total"; }),
            ("exactly one placeholder", ws => ws.Cell("A1").Value = "Name: {{Name}}"),
            ("not valid", ws => ws.Cell("A1").Value = "{{#Items}}"),          // the document parser refuses an unclosed region first
            ("not a valid", ws => ws.Cell("A1").Value = "{{bad name}}"),
        };
        foreach (var (expected, build) in shapes)
        {
            var message = await Problem(build);
            Assert.True(message.Contains(expected), $"expected '{expected}' in: {message}");
        }

        await using var two = Host(template: Xlsx.Save(new Func<XLWorkbook>(() =>
        {
            var wb = new XLWorkbook();
            wb.AddWorksheet("One").Cell("A1").Value = "{{Name}}";
            wb.AddWorksheet("Two").Cell("A1").Value = "x";
            return wb;
        })()));
        Assert.Contains("exactly one sheet", (await Assert.ThrowsAsync<ReportTemplateException>(() => Export(two, [new { Name = "a" }]))).Message);
    }

    [Fact]
    public async Task A_header_in_shared_strings_and_merged_cells_survives_and_a_tenant_can_have_its_own_template()
    {
        await using var host = Host(template: Templates.Sheet(ws =>
        {
            ws.Range("A1:B1").Merge().Value = "Quarterly export";
            ws.Cell("A2").Value = "Name"; ws.Cell("B2").Value = "Price";
            ws.Cell("A3").Value = "{{Name}}"; ws.Cell("B3").Value = "{{Price}}";
        }, "Export"));
        host.Write("_Tenants/acme/Export.xlsx", ExportTemplate());
        File.WriteAllText(Path.Combine(host.Root, "_Tenants", "acme", "Export.xlsx.meta.json"), """{ "mode": "stream" }""");

        using var shared = Templates.Open(await Export(host, [new { Name = "Pen", Price = 2m }]));
        var ws = shared.Worksheet("Export");
        Assert.Equal("Quarterly export", ws.Cell("A1").GetString());
        Assert.True(ws.Cell("A1").IsMerged());
        Assert.Equal("Pen", ws.Cell("A3").GetString());

        using var tenant = Templates.Open(await Export(host, [new { Name = "Pen", Price = 2m, When = new DateTime(2026, 1, 1) }], new ExcelRenderOptions { Tenant = "acme" }));
        Assert.Equal("When", tenant.Worksheet("Export").Cell("C1").GetString());
    }

    // ---- sources ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Rows_come_from_a_data_reader_with_nulls_and_without_regard_to_the_case_of_names()
    {
        var table = new DataTable();
        table.Columns.Add("NAME", typeof(string)); table.Columns.Add("price", typeof(decimal)); table.Columns.Add("When", typeof(DateTime));
        table.Rows.Add("Pen", 1.5m, new DateTime(2026, 1, 1));
        table.Rows.Add(DBNull.Value, 2m, DBNull.Value);
        await using var host = Host();
        await using var reader = table.CreateDataReader();
        using var output = new MemoryStream();

        await Exporter(host).ExportAsync("Export.xlsx", ExcelRows.FromReader(reader), output);

        using var book = Templates.Open(output.ToArray());
        var ws = book.Worksheet("Export");
        Assert.Equal("Pen", ws.Cell("A2").GetString());
        Assert.True(ws.Cell("A3").IsEmpty());
        Assert.True(ws.Cell("C3").IsEmpty());
        Assert.Equal(2, ws.Cell("B3").GetDouble());
    }

    [Fact]
    public async Task A_hundred_thousand_rows_are_exported_and_the_last_one_is_there()
    {
        await using var host = Host(o => { o.MaxOutputBytes = 200L * 1024 * 1024; o.RenderTimeout = TimeSpan.FromMinutes(2); });
        IEnumerable<object> Many()
        {
            for (var i = 1; i <= 100_000; i++) yield return new { Name = "Item " + i, Price = i / 4m, When = new DateTime(2026, 1, 1).AddMinutes(i) };
        }
        using var output = new MemoryStream();

        await Exporter(host).ExportAsync("Export.xlsx", Rows(Many()), output);

        using var stream = new MemoryStream(output.ToArray());
        using var document = SpreadsheetDocument.Open(stream, false);
        var sheet = document.WorkbookPart!.WorksheetParts.Single().Worksheet.GetFirstChild<DocumentFormat.OpenXml.Spreadsheet.SheetData>()!;
        var last = sheet.Elements<DocumentFormat.OpenXml.Spreadsheet.Row>().Last();
        Assert.Equal(100_001u, last.RowIndex!.Value);
        Assert.Equal("Item 100000", last.Elements<DocumentFormat.OpenXml.Spreadsheet.Cell>().First().InlineString!.InnerText);
    }
}
