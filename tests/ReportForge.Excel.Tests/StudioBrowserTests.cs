using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.Playwright;

namespace AspNet.Core.ReportForge.Excel.Tests;

/// <summary>Drives the real studio page in Chromium with an Excel report.</summary>
public sealed class StudioBrowserTests : IAsyncLifetime
{
    private const string Report = "Sales/Order.xlsx";
    private StudioHost _host = null!;
    private IPlaywright _playwright = null!;
    private IBrowser _browser = null!;
    private IPage _page = null!;
    private readonly List<string> _errors = [];

    private IFrameLocator Preview => _page.FrameLocator("#xl");
    private static LocatorAssertionsToContainTextOptions Soon => new() { Timeout = 45_000 };

    private static byte[] Template(string title = "Order")
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Order");
        ws.Cell("A1").Value = title + " {{Number}}";
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("B1").Value = "{{Date}}"; ws.Cell("B1").Style.DateFormat.Format = "yyyy-mm-dd";
        ws.Cell("A3").Value = "{{#Items}}";
        ws.Cell("A4").Value = "{{Items.Name}}"; ws.Cell("B4").Value = "{{Items.Qty}}"; ws.Cell("C4").Value = "{{Items.Price}}";
        ws.Cell("C4").Style.NumberFormat.Format = "#,##0.00";
        ws.Cell("A5").Value = "{{/Items}}";
        ws.Cell("A6").Value = "Total"; ws.Cell("B6").FormulaA1 = "SUM(B4:B4)";
        wb.AddWorksheet("Notes").Cell("A1").Value = "internal";
        wb.Worksheet("Notes").Visibility = XLWorksheetVisibility.Hidden;
        return Xlsx.Save(wb);
    }

    private const string Sample = """{"number":"A-17","date":"2026-12-13","items":[{"name":"Widget","qty":2,"price":1.5},{"name":"Gadget","qty":3,"price":2.25}]}""";

    public async Task InitializeAsync()
    {
        _host = await StudioHost.StartAsync(o => { o.StudioPreviewRows = 500; });
        _host.Write(Report, Template());
        _host.WriteText("Sales/Order.sample.json", Sample);
        _host.WriteText("Page.cshtml", "<p>plain page</p>");
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync();
        _page = await _browser.NewPageAsync(new() { ViewportSize = new() { Width = 1400, Height = 900 } });
        _page.PageError += (_, error) => _errors.Add(error);
        await _page.GotoAsync(_host.Url + "/report-studio");
        await _page.ClickAsync($"button[data-path='{Report}']");
        await Assertions.Expect(Preview.Locator("table")).ToContainTextAsync("Order A-17", Soon);
        await Assertions.Expect(_page.Locator("#live")).ToHaveTextAsync("live");
    }

    public async Task DisposeAsync()
    {
        await _browser.DisposeAsync();
        _playwright.Dispose();
        await _host.DisposeAsync();
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task A_workbook_is_previewed_by_sheet_with_hidden_sheets_marked_and_the_controls_for_Excel()
    {
        await Assertions.Expect(_page.Locator("#xlTabs button")).ToHaveTextAsync(["Order", "Notes (hidden)"]);
        await Assertions.Expect(Preview.Locator("table")).ToContainTextAsync("Widget");
        await Assertions.Expect(Preview.Locator("table")).ToContainTextAsync("2026-12-13");
        await Assertions.Expect(Preview.Locator("table")).ToContainTextAsync("(formula)");
        await Assertions.Expect(_page.Locator("#xlNote")).ToContainTextAsync("Approximate preview");
        await Assertions.Expect(_page.Locator("#download .lbl")).ToHaveTextAsync("Download .xlsx");
        await Assertions.Expect(_page.Locator("#xlSample")).ToBeVisibleAsync();
        await Assertions.Expect(_page.Locator("#modeHtml")).ToBeHiddenAsync();
        await Assertions.Expect(_page.Locator("#paper")).ToBeHiddenAsync();

        await _page.ClickAsync("#xlTabs button:nth-child(2)");
        await Assertions.Expect(Preview.Locator("body")).ToContainTextAsync("This sheet is hidden");
        await Screenshot("studio-excel.png");
    }

    [Fact]
    public async Task The_preview_frame_cannot_run_anything_even_if_the_data_tries()
    {
        var sandbox = await _page.Locator("#xl").GetAttributeAsync("sandbox");
        Assert.Equal("allow-same-origin", sandbox);

        await _page.FillAsync("#json", """{"number":"<script>window.pwned=1</script><img src=x onerror=window.pwned=1>","date":"2026-01-01","items":[]}""");

        await Assertions.Expect(Preview.Locator("table")).ToContainTextAsync("<script>window.pwned=1</script>", Soon);
        Assert.Equal(0, await Preview.Locator("script").CountAsync());
        Assert.Equal(0, await Preview.Locator("img").CountAsync());
        Assert.Equal("undefined", await _page.EvaluateAsync<string>("() => typeof document.getElementById('xl').contentWindow.pwned"));
        Assert.Contains("default-src 'none'", await Preview.Locator("meta[http-equiv]").GetAttributeAsync("content") ?? "");
    }

    [Fact]
    public async Task Editing_the_sample_updates_the_preview_and_the_contract()
    {
        await _page.FillAsync("#json", Sample.Replace("A-17", "Z-99"));
        await Assertions.Expect(Preview.Locator("table")).ToContainTextAsync("Order Z-99", Soon);

        await _page.FillAsync("#json", """{"number":"Z-99","items":[{"name":"x","qty":1}]}""");
        await Assertions.Expect(_page.Locator("#cPlaceholders li.bad")).ToContainTextAsync(["Date", "Items.Price"], Soon);
        await Assertions.Expect(_page.Locator("#cProblems")).ToContainTextAsync("No value for 'Date'");
    }

    [Fact]
    public async Task Selecting_a_placeholder_outlines_its_cell_and_selecting_a_cell_lists_its_placeholders()
    {
        await _page.ClickAsync("#cPlaceholders li[data-path='Items.Qty']");
        await Assertions.Expect(Preview.Locator("td.hl")).ToHaveTextAsync("2");        // the first item's quantity
        Assert.Equal("Order!B3", await _page.Locator("#cPlaceholders li[data-path='Items.Qty']").GetAttributeAsync("data-target"));

        await Preview.Locator("tr[data-r='1'] td[data-c='1']").ClickAsync();
        await Assertions.Expect(_page.Locator("#cPlaceholders li.on")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("Number"));
        await Assertions.Expect(_page.Locator("#status")).ToContainTextAsync("A1: Number");
    }

    [Fact]
    public async Task A_problem_in_the_list_takes_you_to_its_cell_in_the_rendered_workbook()
    {
        await _page.FillAsync("#json", """{"number":"A","date":"2026-01-01","items":[{"name":"a","qty":1},{"name":"b","qty":2,"price":3}]}""");
        var problem = _page.Locator("#cProblems li", new() { HasTextString = "Items.Price" });
        await Assertions.Expect(problem).ToBeVisibleAsync(new() { Timeout = 45_000 });

        await problem.ClickAsync();

        await Assertions.Expect(Preview.Locator("td.hl")).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task The_download_is_a_real_workbook_with_the_samples_data()
    {
        var download = await _page.RunAndWaitForDownloadAsync(() => _page.ClickAsync("#download"));
        Assert.Equal("Order.xlsx", download.SuggestedFilename);
        var path = Path.Combine(Path.GetTempPath(), $"reportforge-{Guid.NewGuid():N}.xlsx");
        try
        {
            await download.SaveAsAsync(path);
            using var wb = new XLWorkbook(path);
            Assert.Equal("Order A-17", wb.Worksheet("Order").Cell("A1").GetString());
            Assert.Equal("Gadget", wb.Worksheet("Order").Cell("A4").GetString());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Generating_a_sample_fills_an_empty_box_and_asks_before_touching_text_that_is_there()
    {
        await _page.FillAsync("#json", "{}");
        await _page.ClickAsync("#xlSample");
        await Assertions.Expect(_page.Locator("#json")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("\"Items\""), new() { Timeout = 45_000 });
        await Assertions.Expect(_page.Locator("#xlChoice")).ToBeHiddenAsync();

        await _page.FillAsync("#json", """{"number":"KEEP"}""");
        await _page.ClickAsync("#xlSample");
        await Assertions.Expect(_page.Locator("#xlChoice")).ToBeVisibleAsync();
        await _page.ClickAsync("#xlCancel");
        Assert.Equal("""{"number":"KEEP"}""", await _page.InputValueAsync("#json"));

        await _page.ClickAsync("#xlSample");
        await _page.ClickAsync("#xlMerge");
        await Assertions.Expect(_page.Locator("#json")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("KEEP[\\s\\S]*\"Items\""), new() { Timeout = 45_000 });
        var merged = JsonDocument.Parse(await _page.InputValueAsync("#json")).RootElement;
        Assert.Equal("KEEP", merged.GetProperty("number").GetString());
        Assert.False(merged.TryGetProperty("Number", out _));

        await _page.ClickAsync("#xlSample");
        await _page.ClickAsync("#xlReplace");
        await Assertions.Expect(_page.Locator("#json")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("^(?![\\s\\S]*KEEP)[\\s\\S]*\"Number\""), new() { Timeout = 45_000 });
        await Assertions.Expect(_page.Locator("#reload")).ToBeVisibleAsync();      // it is an unsaved edit
    }

    [Fact]
    public async Task The_strict_check_reports_in_the_problems_panel()
    {
        await _page.ClickAsync("#xlCheck");
        await Assertions.Expect(_page.Locator("#strictHeading")).ToHaveTextAsync("Strict: passed", new() { Timeout = 45_000 });

        await _page.FillAsync("#json", Sample.Replace("\"items\"", "\"typo\":1,\"items\""));
        await Assertions.Expect(Preview.Locator("table")).ToContainTextAsync("Widget", Soon);
        await _page.ClickAsync("#xlCheck");
        await Assertions.Expect(_page.Locator("#strictHeading")).ToHaveTextAsync("Strict: failed", new() { Timeout = 45_000 });
        await Assertions.Expect(_page.Locator("#cStrict")).ToContainTextAsync("'typo'");
        await Assertions.Expect(_page.Locator("#cUnused")).ToContainTextAsync("typo");
    }

    [Fact]
    public async Task Saving_a_new_template_updates_the_preview_without_touching_the_page()
    {
        _host.Write(Report, Template("Invoice"));

        await Assertions.Expect(Preview.Locator("table")).ToContainTextAsync("Invoice A-17", Soon);
    }

    [Fact]
    public async Task A_template_with_mistakes_shows_each_one_with_its_cell()
    {
        _host.Write(Report, Templates.Sheet(ws => { ws.Cell("A1").Value = "{{bad name}}"; ws.Cell("B2").Value = "{{x"; }));

        await Assertions.Expect(_page.Locator("#error")).ToContainTextAsync("Template error", Soon);
        await Assertions.Expect(_page.Locator("#error")).ToContainTextAsync("S!A1");
        await Assertions.Expect(_page.Locator("#error")).ToContainTextAsync("S!B2");
        Assert.DoesNotContain("line 0", await _page.Locator("#error").InnerTextAsync());
    }

    [Fact]
    public async Task A_long_list_says_how_much_of_it_is_shown()
    {
        await using var small = await StudioHost.StartAsync(o => { o.StudioPreviewRows = 5; o.StudioPreviewItems = 10; });
        small.Write(Report, Template());
        var items = string.Join(",", Enumerable.Range(1, 50).Select(i => $$"""{"name":"n{{i}}","qty":{{i}},"price":1}"""));
        small.WriteText("Sales/Order.sample.json", $$"""{"number":"A","date":"2026-01-01","items":[{{items}}]}""");
        var page = await _browser.NewPageAsync();
        page.PageError += (_, error) => _errors.Add(error);
        await page.GotoAsync(small.Url + "/report-studio");
        await page.ClickAsync($"button[data-path='{Report}']");

        await Assertions.Expect(page.Locator("#xlNote")).ToContainTextAsync("Showing 5 of 53 rows", Soon);
    }

    [Fact]
    public async Task Moving_between_a_workbook_and_an_HTML_report_switches_the_controls()
    {
        await _page.ClickAsync("button[data-path='Page.cshtml']");
        await Assertions.Expect(_page.FrameLocator("#sheet").Locator("p")).ToContainTextAsync("plain page", Soon);
        await Assertions.Expect(_page.Locator("#modeHtml")).ToBeVisibleAsync();
        await Assertions.Expect(_page.Locator("#download .lbl")).ToHaveTextAsync("Download PDF");
        await Assertions.Expect(_page.Locator("#xlSample")).ToBeHiddenAsync();
        await Assertions.Expect(_page.Locator("#contract")).ToBeHiddenAsync();

        await _page.ClickAsync($"button[data-path='{Report}']");
        await Assertions.Expect(Preview.Locator("table")).ToContainTextAsync("Order A-17", Soon);
        await Assertions.Expect(_page.Locator("#download .lbl")).ToHaveTextAsync("Download .xlsx");
        await Assertions.Expect(_page.Locator("#contract")).ToBeVisibleAsync();
    }

    private Task Screenshot(string name) =>
        Environment.GetEnvironmentVariable("REPORTFORGE_SCREENSHOTS") is { } folder
            ? _page.ScreenshotAsync(new() { Path = Path.Combine(folder, name) })
            : Task.CompletedTask;
}
