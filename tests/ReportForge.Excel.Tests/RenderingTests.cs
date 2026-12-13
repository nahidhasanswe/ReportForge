using System.IO.Compression;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class RenderingTests : IAsyncLifetime
{
    private readonly ExcelHost _host = new();
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private async Task<byte[]> Render(byte[] template, object? model, ExcelRenderOptions? options = null)
    {
        _host.Write("Report.xlsx", template);
        return await _host.Engine.RenderExcelAsync("Report.xlsx", model, options);
    }

    private static string[] Leftovers(XLWorkbook workbook) => workbook.Worksheets
        .SelectMany(s => s.CellsUsed()).Where(c => c.DataType == XLDataType.Text && c.GetString().Contains("{{")).Select(c => c.Address.ToString()!).ToArray();

    private static void AssertValidFile(byte[] xlsx)
    {
        using var document = SpreadsheetDocument.Open(new MemoryStream(xlsx), false);
        Assert.Empty(new OpenXmlValidator().Validate(document).Take(3).Select(e => e.Description));
    }

    // ---- a table ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Every_item_gets_a_row_with_the_template_rows_look_and_the_markers_are_gone()
    {
        var bytes = await Render(Templates.Table(), Templates.SampleOrder(items: 4));
        using var wb = Templates.Open(bytes);
        var ws = wb.Worksheet("S");

        Assert.Equal("Report for ACME", ws.Cell("A1").GetString());
        Assert.Equal("Name", ws.Cell("A4").GetString());
        for (var i = 1; i <= 4; i++)
        {
            var row = 4 + i;
            Assert.Equal("Item " + i, ws.Cell(row, 1).GetString());
            Assert.Equal(i % 9, ws.Cell(row, 2).GetDouble());
            Assert.Equal((double)(i * 1.25m), ws.Cell(row, 3).GetDouble());
            Assert.Equal("#,##0.00", ws.Cell(row, 3).Style.NumberFormat.Format);
            Assert.Equal(XLBorderStyleValues.Thin, ws.Cell(row, 1).Style.Border.BottomBorder);
            Assert.Equal(XLColor.LightYellow.Color.ToArgb(), ws.Cell(row, 1).Style.Fill.BackgroundColor.Color.ToArgb());
            Assert.Equal(22, ws.Row(row).Height);
        }
        Assert.Equal("End of report", ws.Cell("A10").GetString());     // the row below the region moved down by 4 rows
        Assert.Empty(Leftovers(wb));
        AssertValidFile(bytes);
    }

    [Fact]
    public async Task One_item_and_no_items_both_work_and_the_rows_below_move_to_fit()
    {
        using var one = Templates.Open(await Render(Templates.Table(), Templates.SampleOrder(items: 1)));
        using var none = Templates.Open(await Render(Templates.Table(), Templates.SampleOrder(items: 0)));

        Assert.Equal("Item 1", one.Worksheet("S").Cell("A5").GetString());
        Assert.Equal("End of report", one.Worksheet("S").Cell("A7").GetString());
        // Without items the two marker rows and the item row go: the footer moves up from row 9 to row 6.
        Assert.Equal("Name", none.Worksheet("S").Cell("A4").GetString());
        Assert.Equal("End of report", none.Worksheet("S").Cell("A6").GetString());
        Assert.Empty(Leftovers(one));
        Assert.Empty(Leftovers(none));
    }

    [Fact]
    public async Task A_null_list_is_the_same_as_an_empty_one()
    {
        var model = Templates.SampleOrder() with { Items = null! };

        using var wb = Templates.Open(await Render(Templates.Table(), model));

        Assert.Equal("End of report", wb.Worksheet("S").Cell("A6").GetString());
    }

    // ---- scalars and formats -----------------------------------------------------------------------------------------

    [Fact]
    public async Task A_whole_cell_placeholder_keeps_the_type_and_one_inside_text_reads_the_same_for_everyone()
    {
        var model = new Dictionary<string, object?>
        {
            ["Amount"] = 1234.56m, ["When"] = new DateTime(2026, 12, 13, 14, 30, 0), ["Name"] = "ACME",
        };

        using var wb = Templates.Open(await Render(Templates.Formats(), model));
        var ws = wb.Worksheet("S");

        Assert.Equal(1234.56, ws.Cell("A1").GetDouble());
        Assert.Equal("#,##0.0", ws.Cell("A1").Style.NumberFormat.Format);
        Assert.Equal(new DateTime(2026, 12, 13, 14, 30, 0), ws.Cell("A2").GetDateTime());
        Assert.Equal("ACME", ws.Cell("A3").GetString());
        Assert.Equal("Amount 1234.56 on 2026-12-13 14:30:00 for ACME", ws.Cell("A4").GetString());
    }

    [Fact]
    public async Task Missing_optional_values_leave_cells_empty()
    {
        var model = new Dictionary<string, object?> { ["Amount"] = null, ["When"] = null, ["Name"] = null };

        using var wb = Templates.Open(await Render(Templates.Formats(), model));
        var ws = wb.Worksheet("S");

        Assert.True(ws.Cell("A1").IsEmpty(XLCellsUsedOptions.Contents));
        Assert.True(ws.Cell("A3").IsEmpty(XLCellsUsedOptions.Contents));
        Assert.Equal("Amount  on  for ", ws.Cell("A4").GetString());
    }

    [Fact]
    public async Task Dictionary_models_work_with_nested_dictionaries_and_any_letter_case()
    {
        var template = Templates.Sheet(ws => { ws.Cell("A1").Value = "{{customer.address.city}}"; ws.Cell("A2").Value = "{{Count}}"; });
        var model = new Dictionary<string, object?>
        {
            ["Customer"] = new Dictionary<string, object?> { ["Address"] = new Dictionary<string, int> { ["City"] = 7 } },
            ["Count"] = 3,
        };

        using var wb = Templates.Open(await Render(template, model));

        Assert.Equal(7, wb.Worksheet("S").Cell("A1").GetDouble());
        Assert.Equal(3, wb.Worksheet("S").Cell("A2").GetDouble());
    }

    [Fact]
    public async Task A_name_in_the_middle_of_the_path_that_is_null_gives_an_empty_cell()
    {
        var template = Templates.Sheet(ws => ws.Cell("A1").Value = "{{Customer.Address.City}}");

        using var wb = Templates.Open(await Render(template, new Dictionary<string, object?> { ["Customer"] = null }));

        Assert.True(wb.Worksheet("S").Cell("A1").IsEmpty(XLCellsUsedOptions.Contents));
    }

    [Fact]
    public async Task A_list_of_plain_values_is_read_with_a_dot()
    {
        var model = new Dictionary<string, object?> { ["Names"] = new[] { "Ann", "Bo", "Cy" } };

        using var wb = Templates.Open(await Render(Templates.ListOfValues(), model));
        var ws = wb.Worksheet("S");

        Assert.Equal(["Ann", "Bo", "Cy"], new[] { ws.Cell("A1").GetString(), ws.Cell("A2").GetString(), ws.Cell("A3").GetString() });
        Assert.Equal("item: Cy", ws.Cell("B3").GetString());
    }

    // ---- what is around a region ------------------------------------------------------------------------------------

    [Fact]
    public async Task Merged_cells_above_and_below_a_region_stay_in_the_right_place()
    {
        using var wb = Templates.Open(await Render(Templates.Merges(), Templates.SampleOrder(items: 4)));
        var merged = wb.Worksheet("S").MergedRanges.Select(r => r.RangeAddress.ToString()!).Order().ToArray();

        // The header merge is unchanged; the two below the region moved down by the 3 rows that 4 items add.
        Assert.Equal(new[] { "A1:D1", "A10:B11", "A9:C9" }.Order().ToArray(), merged);
        Assert.Equal("Footer note", wb.Worksheet("S").Cell("A9").GetString());
    }

    [Fact]
    public async Task A_total_under_the_region_adds_up_every_item_and_not_other_sheets()
    {
        var bytes = await Render(Templates.Totals(), Templates.SampleOrder(items: 4));
        using var wb = Templates.Open(bytes);
        var ws = wb.Worksheet("S");

        Assert.Equal("SUM(B4:B7)", ws.Cell("B8").FormulaA1);
        Assert.Equal("SUM(C4:C7)", ws.Cell("C8").FormulaA1);
        Assert.Equal("SUM(Other!B5:B5)", ws.Cell("D8").FormulaA1);
    }

    [Fact]
    public async Task A_conditional_format_on_the_item_row_covers_every_item_row_once()
    {
        using var wb = Templates.Open(await Render(Templates.ConditionalFormat(), Templates.SampleOrder(items: 4)));
        var formats = wb.Worksheet("S").ConditionalFormats.ToList();

        var only = Assert.Single(formats);
        Assert.Equal("B4:B7", Assert.Single(only.Ranges).RangeAddress.ToString());
    }

    [Fact]
    public async Task Two_sheets_expand_independently_from_their_own_lists()
    {
        using var wb = Templates.Open(await Render(Templates.TwoSheets(), Templates.SampleOrder(items: 5)));

        Assert.Equal("Item 5", wb.Worksheet("A").Cell("A8").GetString());
        Assert.Equal("Region 3", wb.Worksheet("B").Cell("A3").GetString());
        Assert.Equal(3, wb.Worksheet("B").Cell("B3").GetDouble());
        Assert.Empty(Leftovers(wb));
    }

    [Fact]
    public async Task An_item_of_two_rows_repeats_both_with_its_own_text_and_formulas_and_values_from_the_model()
    {
        var model = new Dictionary<string, object?>
        {
            ["Currency"] = "EUR",
            ["Items"] = new[] { new Line("a", 2, 3m), new Line("b", 4, 5m), new Line("c", 6, 7m) },
        };

        using var wb = Templates.Open(await Render(Templates.TwoRowItem(), model));
        var ws = wb.Worksheet("S");

        // rows 1-2 are item a, 3-4 item b, 5-6 item c, and "after" follows
        Assert.Equal(["a", "b", "c"], new[] { ws.Cell("A1").GetString(), ws.Cell("A3").GetString(), ws.Cell("A5").GetString() });
        Assert.All(new[] { 2, 4, 6 }, row => Assert.Equal("Note", ws.Cell(row, 1).GetString()));
        Assert.All(new[] { 2, 4, 6 }, row => Assert.Equal("EUR", ws.Cell(row, 2).GetString()));
        Assert.Equal("B1*C1", ws.Cell("D1").FormulaA1);
        Assert.Equal("B3*C3", ws.Cell("D3").FormulaA1);
        Assert.Equal("B5*C5", ws.Cell("D5").FormulaA1);
        Assert.True(ws.Cell("A3").Style.Font.Bold);
        Assert.Equal("after", ws.Cell("A7").GetString());
    }

    // ---- errors ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_value_the_model_does_not_have_is_an_error_that_names_the_cell_and_not_the_data()
    {
        var model = new Dictionary<string, object?> { ["Name"] = "SECRET-NAME", ["When"] = DateTime.Now };

        var error = await Assert.ThrowsAsync<ReportModelException>(() => Render(Templates.Formats(), model));

        Assert.Contains("Amount", error.Message);
        Assert.Contains("S!A1", error.Message);
        Assert.DoesNotContain("SECRET-NAME", error.Message);
    }

    [Fact]
    public async Task A_list_the_model_does_not_have_or_that_is_not_a_list_is_an_error()
    {
        var missing = await Assert.ThrowsAsync<ReportModelException>(() => Render(Templates.Table(), new Dictionary<string, object?> { ["Customer"] = "x", ["Date"] = DateTime.Now }));
        var text = await Assert.ThrowsAsync<ReportModelException>(() => Render(Templates.Table(), new Dictionary<string, object?> { ["Customer"] = "x", ["Date"] = DateTime.Now, ["Items"] = "not a list" }));

        Assert.Contains("'Items'", missing.Message);
        Assert.Contains("not a list", text.Message);
    }

    [Fact]
    public async Task A_value_that_cannot_be_a_cell_is_an_error_that_names_the_type()
    {
        var model = new Dictionary<string, object?> { ["Name"] = new Uri("http://secret.example/token"), ["Amount"] = 1m, ["When"] = DateTime.Now };

        var error = await Assert.ThrowsAsync<ReportModelException>(() => Render(Templates.Formats(), model));

        Assert.Contains("Uri", error.Message);
        Assert.DoesNotContain("secret.example", error.Message);
    }

    // ---- safety ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Names_from_the_data_that_look_like_formulas_are_text_in_a_big_table()
    {
        var evil = new[] { "=1+1", "+cmd|' /C calc'!A0", "@SUM(1)", "=HYPERLINK(\"http://attacker.example\",\"x\")" };
        var model = Templates.SampleOrder() with { Items = evil.Select(n => new Line(n, 1, 1m)).ToList() };

        var bytes = await Render(Templates.Table(), model);

        using var zip = new ZipArchive(new MemoryStream(bytes));
        var sheetXml = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open()).ReadToEnd();
        Assert.DoesNotMatch(new Regex(@"<(\w+:)?f[ >/]"), sheetXml);
        using var wb = Templates.Open(bytes);
        Assert.Equal(evil, Enumerable.Range(5, 4).Select(r => wb.Worksheet("S").Cell(r, 1).GetString()));
        Assert.All(Enumerable.Range(5, 4), r => Assert.True(wb.Worksheet("S").Cell(r, 1).Style.IncludeQuotePrefix));
    }

    [Fact]
    public async Task A_template_cannot_read_through_to_reflection_or_the_process()
    {
        var template = Templates.Sheet(ws =>
        {
            ws.Cell("A1").Value = "{{Customer.GetType}}";
            ws.Cell("A2").Value = "{{Customer.Length}}";
        });
        // Length is a public property of text, so it is readable; methods and types are not.
        var model = new Dictionary<string, object?> { ["Customer"] = "ACME" };

        var error = await Assert.ThrowsAsync<ReportModelException>(() => Render(template, model));

        Assert.Contains("GetType", error.Message);
    }

    [Fact]
    public async Task Properties_that_hold_types_streams_or_delegates_are_not_readable()
    {
        var template = Templates.Sheet(ws => ws.Cell("A1").Value = "{{Thing.Type.Assembly.FullName}}");
        var model = new Dictionary<string, object?> { ["Thing"] = new { Type = typeof(string) } };

        await Assert.ThrowsAsync<ReportModelException>(() => Render(template, model));
    }

    [Fact]
    public async Task The_workbook_carries_nothing_about_who_made_the_template()
    {
        var bytes = await Render(Templates.Table(), Templates.SampleOrder(), new ExcelRenderOptions { DocumentTitle = "Monthly\u0001 sales" });

        using var wb = Templates.Open(bytes);
        Assert.Equal("ReportForge", wb.Properties.Author);
        Assert.Equal("ReportForge", wb.Properties.LastModifiedBy);
        Assert.Equal("Monthly sales", wb.Properties.Title);
        Assert.True(string.IsNullOrEmpty(wb.Properties.Company));
    }

    [Fact]
    public async Task Excel_is_told_to_calculate_when_the_file_is_opened()
    {
        var bytes = await Render(Templates.Totals(), Templates.SampleOrder());

        using var zip = new ZipArchive(new MemoryStream(bytes));
        var workbookXml = new StreamReader(zip.GetEntry("xl/workbook.xml")!.Open()).ReadToEnd();
        Assert.Contains("fullCalcOnLoad=\"1\"", workbookXml);
    }

    // ---- size --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_big_table_has_every_row_in_order()
    {
        var model = Templates.SampleOrder(items: 20_000);

        var bytes = await Render(Templates.Wide(10), model);

        using var wb = Templates.Open(bytes);
        var ws = wb.Worksheet("S");
        Assert.Equal(20_000, ws.LastRowUsed()!.RowNumber());
        Assert.Equal("Item 1", ws.Cell(1, 1).GetString());
        Assert.Equal("Item 10000", ws.Cell(10_000, 1).GetString());
        Assert.Equal("Item 20000", ws.Cell(20_000, 1).GetString());
        Assert.Equal(XLBorderStyleValues.Thin, ws.Cell(20_000, 10).Style.Border.BottomBorder);
        AssertValidFile(bytes);
    }
}
