using ClosedXML.Excel;

namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class DomFixesTests : IAsyncLifetime
{
    private readonly ExcelHost _host = new();
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private async Task<byte[]> Render(byte[] template, object? model, ExcelRenderOptions? options = null)
    {
        _host.Write("Report.xlsx", template);
        return await _host.Engine.RenderExcelAsync("Report.xlsx", model, options);
    }

    private static byte[] CrossSheet(string reference, string sheetName = "Data")
    {
        using var wb = new XLWorkbook();
        var summary = wb.AddWorksheet("Summary");
        var data = wb.AddWorksheet(sheetName);
        data.Cell("A1").Value = "Title";
        data.Cell("A2").Value = "{{#Items}}"; data.Cell("A3").Value = "{{Items.Name}}"; data.Cell("B3").Value = "{{Items.Qty}}";
        data.Cell("A4").Value = "{{/Items}}";
        data.Cell("A5").Value = "Footer";
        summary.Cell("A1").FormulaA1 = $"SUM({reference})";
        summary.Cell("A2").FormulaA1 = "SUM(Other!B3:B3)";
        wb.AddWorksheet("Other").Cell("B3").Value = 5;
        return Xlsx.Save(wb);
    }

    [Theory]
    [InlineData("Data!B3:B3", "Data")]
    [InlineData("data!$B$3:$B$3", "Data")]
    [InlineData("'My Sheet'!B3:B3", "My Sheet")]
    [InlineData("Data!B1:B5", "Data")]
    public async Task A_formula_on_another_sheet_over_the_rows_of_a_region_is_refused_with_a_clear_message(string reference, string sheetName)
    {
        var error = await Assert.ThrowsAsync<ReportTemplateException>(
            () => Render(CrossSheet(reference, sheetName), Templates.SampleOrder(items: 5)));

        Assert.Contains("Summary!A1", error.Message);
        Assert.Contains("repeating region 'Items'", error.Message);
    }

    [Fact]
    public async Task A_formula_on_another_sheet_that_points_below_a_region_follows_the_moved_row()
    {
        using var template = new XLWorkbook();
        var summary = template.AddWorksheet("Summary");
        var data = template.AddWorksheet("Data");
        data.Cell("A2").Value = "{{#Items}}"; data.Cell("A3").Value = "{{Items.Name}}"; data.Cell("A4").Value = "{{/Items}}";
        data.Cell("A5").Value = "Footer"; data.Cell("B5").Value = 42;
        summary.Cell("A1").FormulaA1 = "Data!B5";
        summary.Cell("A2").FormulaA1 = "Data!B1";

        using var wb = Templates.Open(await Render(Xlsx.Save(template), Templates.SampleOrder(items: 5)));

        Assert.Equal("Footer", wb.Worksheet("Data").Cell("A7").GetString());
        Assert.Equal("Data!B7", wb.Worksheet("Summary").Cell("A1").FormulaA1);
        Assert.Equal(42, wb.Worksheet("Summary").Cell("A1").Value.GetNumber());
    }

    [Fact]
    public async Task Custom_properties_and_comment_authors_of_the_template_do_not_reach_the_output()
    {
        using var template = new XLWorkbook();
        template.CustomProperties.Add("Secret", "alice@example.com");
        var ws = template.AddWorksheet("S");
        ws.Cell("A1").Value = "{{Customer}}";
        ws.Cell("A2").Value = "note";
        var comment = ws.Cell("A2").CreateComment();
        comment.AddText("check this");
        comment.Author = "Alice Example";
        var bytes = Xlsx.Save(template);
        using (var check = Templates.Open(bytes))
        {
            Assert.NotEmpty(check.CustomProperties);                              // the template does carry them
            Assert.Equal("Alice Example", check.Worksheet("S").Cell("A2").GetComment().Author);
        }

        var output = await Render(bytes, Templates.SampleOrder());

        using var wb = Templates.Open(output);
        Assert.Empty(wb.CustomProperties);
        Assert.Equal("ReportForge", wb.Worksheet("S").Cell("A2").GetComment().Author);
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(output));
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            var text = reader.ReadToEnd();
            Assert.DoesNotContain("Alice Example", text);
            Assert.DoesNotContain("alice@example.com", text);
        }
    }
}
