using System.Text.Json;
using ClosedXML.Excel;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AspNet.Core.ReportForge.Mcp.Tests;

/// <summary>The tools that change Excel templates: off unless asked for, and checked like an upload in the studio.</summary>
public sealed class McpWriteTests
{
    private static async Task<(bool Failed, string Text)> Call(McpClient client, string tool, Dictionary<string, object?>? arguments = null)
    {
        var result = await client.CallToolAsync(tool, arguments);
        return (result.IsError == true, string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
    }

    private static string VersionOf(string json) => JsonDocument.Parse(json).RootElement.GetProperty("version").GetString()!;

    private static Dictionary<string, object?> Edit(string version, params object[] edits) =>
        new() { ["report"] = "Orders.xlsx", ["version"] = version, ["edits"] = edits };

    private static object Cell(string sheet, string cell, string? value = null, string? formula = null, bool clear = false) =>
        new Dictionary<string, object?> { ["sheet"] = sheet, ["cell"] = cell, ["value"] = value, ["formula"] = formula, ["clear"] = clear };

    private static byte[] Workbook(string text)
    {
        using var book = new XLWorkbook();
        book.AddWorksheet("S").Cell("A1").Value = text;
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    private static string Disk(McpHost host, string name)
    {
        using var book = new XLWorkbook(Path.Combine(host.Reports, name));
        return book.Worksheet("Sales").Cell("A1").GetString();
    }

    [Fact]
    public async Task Writing_is_off_by_default_but_reading_a_template_works()
    {
        await using var host = await McpHost.StartAsync();
        await using var client = await host.ConnectAsync();

        var read = await Call(client, "read_excel_template", new() { ["report"] = "Orders.xlsx" });
        var edit = await Call(client, "edit_excel_cells", Edit(VersionOf(read.Text), Cell("Sales", "A1", "x")));
        var upload = await Call(client, "upload_excel_template", new() { ["path"] = "New.xlsx", ["contentBase64"] = Convert.ToBase64String(Workbook("x")) });

        Assert.False(read.Failed, read.Text);
        Assert.Contains("Report for {{Customer}}", read.Text);
        Assert.Contains("=B3*2", read.Text);
        Assert.True(edit.Failed);
        Assert.Contains("AllowWrites", edit.Text);
        Assert.True(upload.Failed);
        Assert.Equal("Report for {{Customer}}", Disk(host, "Orders.xlsx"));
        Assert.False(File.Exists(Path.Combine(host.Reports, "New.xlsx")));
    }

    [Fact]
    public async Task Each_switch_is_needed()
    {
        // MCP option off, editing on
        await using (var host = await McpHost.StartAsync(writes: true, allowWritesOption: false))
        {
            await using var client = await host.ConnectAsync();
            var read = await Call(client, "read_excel_template", new() { ["report"] = "Orders.xlsx" });
            var edit = await Call(client, "edit_excel_cells", Edit(VersionOf(read.Text), Cell("Sales", "A1", "x")));
            Assert.True(edit.Failed);
            Assert.Contains("AllowWrites", edit.Text);
        }

        // Not Development: the endpoint itself answers only in Development, so a write cannot be reached at all.
        await using var production = await McpHost.StartAsync("Production", writes: true);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, await production.Probe());
    }

    [Fact]
    public async Task A_cell_can_be_edited_and_the_version_changes()
    {
        await using var host = await McpHost.StartAsync(writes: true);
        await using var client = await host.ConnectAsync();
        var version = VersionOf((await Call(client, "read_excel_template", new() { ["report"] = "Orders.xlsx" })).Text);

        var edit = await Call(client, "edit_excel_cells", Edit(version, Cell("Sales", "A1", "Invoice for {{Customer}}")));

        Assert.False(edit.Failed, edit.Text);
        Assert.NotEqual(version, VersionOf(edit.Text));
        Assert.Equal("Invoice for {{Customer}}", Disk(host, "Orders.xlsx"));
        var render = await Call(client, "render_excel", new() { ["report"] = "Orders.xlsx" });
        Assert.Contains("Invoice for Ada", render.Text);
    }

    [Fact]
    public async Task A_stale_version_is_refused_and_nothing_is_written()
    {
        await using var host = await McpHost.StartAsync(writes: true);
        await using var client = await host.ConnectAsync();
        var version = VersionOf((await Call(client, "read_excel_template", new() { ["report"] = "Orders.xlsx" })).Text);
        Assert.False((await Call(client, "edit_excel_cells", Edit(version, Cell("Sales", "A1", "first")))).Failed);

        var second = await Call(client, "edit_excel_cells", Edit(version, Cell("Sales", "A1", "second")));

        Assert.True(second.Failed);
        Assert.Contains("changed since", second.Text);
        Assert.Equal("first", Disk(host, "Orders.xlsx"));
    }

    [Fact]
    public async Task Text_that_starts_with_an_equals_sign_stays_text()
    {
        await using var host = await McpHost.StartAsync(writes: true);
        await using var client = await host.ConnectAsync();
        var version = VersionOf((await Call(client, "read_excel_template", new() { ["report"] = "Orders.xlsx" })).Text);

        Assert.False((await Call(client, "edit_excel_cells", Edit(version, Cell("Sales", "A1", "=SUM(1,2)")))).Failed);

        using var book = new XLWorkbook(Path.Combine(host.Reports, "Orders.xlsx"));
        Assert.False(book.Worksheet("Sales").Cell("A1").HasFormula);
        Assert.Equal("=SUM(1,2)", book.Worksheet("Sales").Cell("A1").GetString());
    }

    [Theory]
    [InlineData("Nope", "A1", "x", null, "no sheet")]
    [InlineData("Sales", "ZZZZZ99999999", "x", null, "not a cell address")]
    [InlineData("Sales", "A1", "{{Bad|Name}}", null, "")]
    [InlineData("Sales", "A1", null, "WEBSERVICE(\"http://example.com/\"&B1)", "outside the workbook")]
    [InlineData("Sales", "A1", null, "[1]Sheet1!A1", "outside the workbook")]
    [InlineData("Sales", "A1", null, "hyperlink(\"x\")", "outside the workbook")]
    public async Task A_bad_edit_is_refused_and_nothing_is_written(string sheet, string cell, string? value, string? formula, string reason)
    {
        await using var host = await McpHost.StartAsync(writes: true);
        await using var client = await host.ConnectAsync();
        var version = VersionOf((await Call(client, "read_excel_template", new() { ["report"] = "Orders.xlsx" })).Text);

        var result = await Call(client, "edit_excel_cells", Edit(version, Cell(sheet, cell, value, formula)));

        Assert.True(result.Failed, result.Text);
        Assert.Contains(reason, result.Text);
        Assert.Equal("Report for {{Customer}}", Disk(host, "Orders.xlsx"));
        Assert.Empty(Directory.GetFiles(host.Reports, "*.tmp*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Too_many_edits_or_none_or_two_kinds_at_once_are_refused()
    {
        await using var host = await McpHost.StartAsync(writes: true);
        await using var client = await host.ConnectAsync();
        var version = VersionOf((await Call(client, "read_excel_template", new() { ["report"] = "Orders.xlsx" })).Text);

        var many = await Call(client, "edit_excel_cells", Edit(version, Enumerable.Range(0, 201).Select(i => Cell("Sales", "A1", "x")).ToArray()));
        var none = await Call(client, "edit_excel_cells", Edit(version));
        var both = await Call(client, "edit_excel_cells", Edit(version, Cell("Sales", "A1", "x", "1+1")));
        var huge = await Call(client, "edit_excel_cells", Edit(version, Cell("Sales", "A1", new string('a', 40_000))));

        Assert.All(new[] { many, none, both, huge }, r => Assert.True(r.Failed, r.Text));
        Assert.Contains("At most 200", many.Text);
        Assert.Contains("exactly one", both.Text);
        Assert.Equal("Report for {{Customer}}", Disk(host, "Orders.xlsx"));
    }

    [Fact]
    public async Task A_cell_can_be_cleared_and_a_formula_set()
    {
        await using var host = await McpHost.StartAsync(writes: true);
        await using var client = await host.ConnectAsync();
        var version = VersionOf((await Call(client, "read_excel_template", new() { ["report"] = "Orders.xlsx" })).Text);

        var result = await Call(client, "edit_excel_cells", Edit(version, Cell("Sales", "A1", clear: true), Cell("Sales", "D3", formula: "=B3*3")));

        Assert.False(result.Failed, result.Text);
        using var book = new XLWorkbook(Path.Combine(host.Reports, "Orders.xlsx"));
        Assert.True(book.Worksheet("Sales").Cell("A1").IsEmpty());
        Assert.Equal("B3*3", book.Worksheet("Sales").Cell("D3").FormulaA1);
    }

    [Fact]
    public async Task Two_edits_from_the_same_version_let_one_win()
    {
        await using var host = await McpHost.StartAsync(writes: true);
        await using var client = await host.ConnectAsync();
        await using var other = await host.ConnectAsync();
        var version = VersionOf((await Call(client, "read_excel_template", new() { ["report"] = "Orders.xlsx" })).Text);

        var results = await Task.WhenAll(
            Call(client, "edit_excel_cells", Edit(version, Cell("Sales", "A1", "one"))),
            Call(other, "edit_excel_cells", Edit(version, Cell("Sales", "A1", "two"))));

        Assert.Equal(1, results.Count(r => !r.Failed));
        Assert.Contains(Disk(host, "Orders.xlsx"), new[] { "one", "two" });
    }

    [Fact]
    public async Task A_new_workbook_can_be_uploaded_but_not_over_an_existing_path_without_a_version()
    {
        await using var host = await McpHost.StartAsync(writes: true);
        await using var client = await host.ConnectAsync();
        var content = Convert.ToBase64String(Workbook("Hello {{Name}}"));

        var created = await Call(client, "upload_excel_template", new() { ["path"] = "Sub/Fresh.xlsx", ["contentBase64"] = content });
        var again = await Call(client, "upload_excel_template", new() { ["path"] = "Sub/Fresh.xlsx", ["contentBase64"] = content });
        var overOther = await Call(client, "upload_excel_template", new() { ["path"] = "Orders.xlsx", ["contentBase64"] = content });

        Assert.False(created.Failed, created.Text);
        Assert.True(File.Exists(Path.Combine(host.Reports, "Sub", "Fresh.xlsx")));
        Assert.True(again.Failed);
        Assert.True(overOther.Failed);
        Assert.Equal("Report for {{Customer}}", Disk(host, "Orders.xlsx"));
    }

    [Fact]
    public async Task An_existing_template_can_be_replaced_with_its_version()
    {
        await using var host = await McpHost.StartAsync(writes: true);
        await using var client = await host.ConnectAsync();
        var version = VersionOf((await Call(client, "read_excel_template", new() { ["report"] = "Orders.xlsx" })).Text);

        var replaced = await Call(client, "upload_excel_template", new()
        { ["path"] = "Orders.xlsx", ["contentBase64"] = Convert.ToBase64String(Workbook("Replaced {{Customer}}")), ["version"] = version });
        var stale = await Call(client, "upload_excel_template", new()
        { ["path"] = "Orders.xlsx", ["contentBase64"] = Convert.ToBase64String(Workbook("Again")), ["version"] = version });

        Assert.False(replaced.Failed, replaced.Text);
        Assert.True(stale.Failed);
        using var book = new XLWorkbook(Path.Combine(host.Reports, "Orders.xlsx"));
        Assert.Equal("Replaced {{Customer}}", book.Worksheet("S").Cell("A1").GetString());
    }

    [Theory]
    [InlineData("not base64 !!!")]
    [InlineData("aGVsbG8=")]                                          // "hello": valid base64, not a zip
    public async Task Bad_content_is_refused(string content)
    {
        await using var host = await McpHost.StartAsync(writes: true);
        await using var client = await host.ConnectAsync();

        var result = await Call(client, "upload_excel_template", new() { ["path"] = "Bad.xlsx", ["contentBase64"] = content });

        Assert.True(result.Failed);
        Assert.False(File.Exists(Path.Combine(host.Reports, "Bad.xlsx")));
    }

    [Fact]
    public async Task A_workbook_with_a_macro_is_refused()
    {
        await using var host = await McpHost.StartAsync(writes: true);
        await using var client = await host.ConnectAsync();
        using var source = new MemoryStream();
        source.Write(Workbook("x"));
        using (var zip = new System.IO.Compression.ZipArchive(source, System.IO.Compression.ZipArchiveMode.Update, leaveOpen: true))
            using (var w = new StreamWriter(zip.CreateEntry("xl/vbaProject.bin").Open())) w.Write("macro");

        var result = await Call(client, "upload_excel_template", new() { ["path"] = "Macro.xlsx", ["contentBase64"] = Convert.ToBase64String(source.ToArray()) });

        Assert.True(result.Failed);
        Assert.Contains("xl/vbaProject.bin", result.Text);
        Assert.False(File.Exists(Path.Combine(host.Reports, "Macro.xlsx")));
    }

    [Theory]
    [InlineData("../Escaped.xlsx")]
    [InlineData("_Layouts/Hidden.xlsx")]
    [InlineData(".hidden/A.xlsx")]
    [InlineData("A.xlsm")]
    [InlineData("/etc/x.xlsx")]
    public async Task Paths_outside_the_rules_are_refused(string path)
    {
        await using var host = await McpHost.StartAsync(writes: true);
        await using var client = await host.ConnectAsync();

        var result = await Call(client, "upload_excel_template", new() { ["path"] = path, ["contentBase64"] = Convert.ToBase64String(Workbook("x")) });

        Assert.True(result.Failed, result.Text);
        Assert.False(File.Exists(Path.Combine(host.Reports, "..", "Escaped.xlsx")));
        Assert.False(File.Exists(Path.Combine(host.Reports, "_Layouts", "Hidden.xlsx")));
    }

    [Fact]
    public async Task Editing_a_report_that_is_not_Excel_or_not_listed_is_refused()
    {
        await using var host = await McpHost.StartAsync(writes: true);
        await using var client = await host.ConnectAsync();

        var razor = await Call(client, "edit_excel_cells", new() { ["report"] = "Two.cshtml", ["version"] = "x", ["edits"] = new object[] { Cell("S", "A1", "x") } });
        var missing = await Call(client, "edit_excel_cells", new() { ["report"] = "Nope.xlsx", ["version"] = "x", ["edits"] = new object[] { Cell("S", "A1", "x") } });

        Assert.True(razor.Failed);
        Assert.True(missing.Failed);
    }
}
