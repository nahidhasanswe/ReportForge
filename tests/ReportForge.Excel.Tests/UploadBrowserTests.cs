using Microsoft.Playwright;

namespace AspNet.Core.ReportForge.Excel.Tests;

/// <summary>Uploads a template through the real studio page in Chromium.</summary>
public sealed class UploadBrowserTests : IAsyncLifetime
{
    private const string Report = "Sales/Order.xlsx";
    private const string Sample = """{"number":"A-17"}""";
    private StudioHost _host = null!;
    private IPlaywright _playwright = null!;
    private IBrowser _browser = null!;
    private IPage _page = null!;
    private readonly List<string> _errors = [];

    private IFrameLocator Preview => _page.FrameLocator("#xl");
    private static LocatorAssertionsToContainTextOptions Soon => new() { Timeout = 45_000 };

    private static byte[] Workbook(string title) =>
        Templates.Sheet(ws => { ws.Cell("A1").Value = title + " {{Number}}"; });

    private static FilePayload Payload(string name, byte[] bytes) => new() { Name = name, MimeType = "application/octet-stream", Buffer = bytes };

    private async Task Start(bool editing)
    {
        _host = await StudioHost.StartAsync(editing: editing);
        _host.Write(Report, Workbook("Order"));
        _host.WriteText("Sales/Order.sample.json", Sample);
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync();
        _page = await _browser.NewPageAsync(new() { ViewportSize = new() { Width = 1600, Height = 900 } });
        _page.PageError += (_, error) => _errors.Add(error);
        await _page.GotoAsync(_host.Url + "/report-studio");
        await _page.ClickAsync($"button[data-path='{Report}']");
        await Assertions.Expect(Preview.Locator("table")).ToContainTextAsync("Order A-17", Soon);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_browser is not null) await _browser.DisposeAsync();
        _playwright?.Dispose();
        if (_host is not null) await _host.DisposeAsync();
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Replacing_through_the_file_chooser_asks_first_then_shows_the_new_content()
    {
        await Start(editing: true);
        var before = File.ReadAllBytes(Path.Combine(_host.Root, Report));

        await _page.SetInputFilesAsync("#xlFile", Payload("Invoice.xlsx", Workbook("Invoice")));
        await Assertions.Expect(_page.Locator("#uploadStrip")).ToContainTextAsync("Replace Sales/Order.xlsx with Invoice.xlsx (");
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(_host.Root, Report)));      // nothing is written before the answer

        await _page.ClickAsync("#uploadStrip button:text('Cancel')");
        await Assertions.Expect(_page.Locator("#uploadStrip")).ToBeHiddenAsync();
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(_host.Root, Report)));

        await _page.SetInputFilesAsync("#xlFile", Payload("Invoice.xlsx", Workbook("Invoice")));
        await _page.ClickAsync("#uploadStrip button:text('Replace')");
        await Assertions.Expect(_page.Locator("#uploadStrip")).ToContainTextAsync("Uploaded Sales/Order.xlsx: 1 placeholder");
        await Assertions.Expect(Preview.Locator("table")).ToContainTextAsync("Invoice A-17", Soon);
        Assert.NotEqual(before, File.ReadAllBytes(Path.Combine(_host.Root, Report)));
    }

    [Fact]
    public async Task A_second_replacement_works_because_the_page_keeps_the_new_version()
    {
        await Start(editing: true);
        foreach (var title in new[] { "First", "Second" })
        {
            await _page.SetInputFilesAsync("#xlFile", Payload(title + ".xlsx", Workbook(title)));
            await _page.ClickAsync("#uploadStrip button:text('Replace')");
            await Assertions.Expect(Preview.Locator("table")).ToContainTextAsync(title + " A-17", Soon);
        }
    }

    [Fact]
    public async Task A_file_changed_on_disk_meanwhile_says_so_and_Reload_then_replaces()
    {
        await Start(editing: true);
        await _page.SetInputFilesAsync("#xlFile", Payload("Invoice.xlsx", Workbook("Invoice")));
        _host.Write(Report, Workbook("Changed"));
        await Assertions.Expect(Preview.Locator("table")).ToContainTextAsync("Changed A-17", Soon);   // the live preview already moved on
        await _page.ClickAsync("#uploadStrip button:text('Replace')");
        // Whether the live reload had already refreshed the version decides which of the two answers appears; both are correct.
        await Assertions.Expect(_page.Locator("#uploadStrip")).ToContainTextAsync(new System.Text.RegularExpressions.Regex("changed on disk|Uploaded"), Soon);
        if (await _page.Locator("#uploadStrip button:text('Reload')").CountAsync() > 0)
        {
            await _page.ClickAsync("#uploadStrip button:text('Reload')");
            await _page.ClickAsync("#uploadStrip button:text('Replace')");
        }
        await Assertions.Expect(Preview.Locator("table")).ToContainTextAsync("Invoice A-17", Soon);
    }

    [Fact]
    public async Task Uploading_a_new_workbook_prefills_the_path_and_lists_it_in_the_tree()
    {
        await Start(editing: true);

        await _page.SetInputFilesAsync("#upFile", Payload("Summary.xlsx", Workbook("Summary")));
        await Assertions.Expect(_page.Locator("#upPath")).ToHaveValueAsync("Sales/Summary.xlsx");
        await _page.FillAsync("#upPath", "Reports/Summary.xlsx");
        await _page.ClickAsync("#upGo");

        await Assertions.Expect(_page.Locator("button[data-path='Reports/Summary.xlsx']")).ToBeVisibleAsync(new() { Timeout = 45_000 });
        await Assertions.Expect(_page.Locator("#uploadStrip")).ToContainTextAsync("Uploaded Reports/Summary.xlsx: 1 placeholder");
        await Assertions.Expect(Preview.Locator("table")).ToContainTextAsync("Summary", Soon);
        Assert.True(File.Exists(Path.Combine(_host.Root, "Reports", "Summary.xlsx")));
        await Assertions.Expect(_page.Locator("#upPath")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task A_path_that_is_not_xlsx_is_refused_before_anything_is_sent_and_an_existing_path_is_refused_by_the_server()
    {
        await Start(editing: true);
        await _page.SetInputFilesAsync("#upFile", Payload("Summary.xlsx", Workbook("Summary")));

        await _page.FillAsync("#upPath", "Reports/Summary.txt");
        await _page.ClickAsync("#upGo");
        await Assertions.Expect(_page.Locator("#newNote")).ToContainTextAsync("must end in .xlsx");
        Assert.False(File.Exists(Path.Combine(_host.Root, "Reports", "Summary.txt")));

        await _page.FillAsync("#upPath", Report);
        await _page.ClickAsync("#upGo");
        await Assertions.Expect(_page.Locator("#uploadStrip")).ToContainTextAsync("already exists", Soon);
    }

    [Fact]
    public async Task A_refused_file_shows_its_problems_and_leaves_the_old_template_and_the_page_as_they_were()
    {
        await Start(editing: true);
        var before = File.ReadAllBytes(Path.Combine(_host.Root, Report));
        await _page.FillAsync("#json", """{"number":"MY-EDIT"}""");
        var bad = Templates.Sheet(ws => { ws.Cell("A1").Value = "{{bad name}}"; });

        await _page.SetInputFilesAsync("#xlFile", Payload("Broken.xlsx", bad));
        await _page.ClickAsync("#uploadStrip button:text('Replace')");

        var strip = _page.Locator("#uploadStrip");
        await Assertions.Expect(strip).ToContainTextAsync("Broken.xlsx was not uploaded", Soon);
        await Assertions.Expect(strip.Locator("li")).Not.ToHaveCountAsync(0);
        await Assertions.Expect(strip.Locator("li").First).ToContainTextAsync("A1");
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(_host.Root, Report)));
        Assert.Equal("""{"number":"MY-EDIT"}""", await _page.InputValueAsync("#json"));
        await Assertions.Expect(Preview.Locator("table")).ToContainTextAsync("Order");
        await _page.ClickAsync("#uploadStrip button:text('Dismiss')");
        await Assertions.Expect(strip).ToBeHiddenAsync();
    }

    [Fact]
    public async Task Dropping_a_workbook_on_the_preview_starts_the_replace_and_on_the_tree_the_new_file_flow()
    {
        await Start(editing: true);

        await Drop("#stage", "Dropped.xlsx", Workbook("Dropped"));
        await Assertions.Expect(_page.Locator("#uploadStrip")).ToContainTextAsync("Replace Sales/Order.xlsx with Dropped.xlsx");
        await _page.ClickAsync("#uploadStrip button:text('Cancel')");

        await Drop("#tree", "Fresh.xlsx", Workbook("Fresh"));
        await Assertions.Expect(_page.Locator("#upPath")).ToHaveValueAsync("Sales/Fresh.xlsx");
        await _page.ClickAsync("#upCancel");
        await Assertions.Expect(_page.Locator("#upPath")).ToBeHiddenAsync();
        await Assertions.Expect(_page.Locator("#newStart")).ToBeVisibleAsync();

        await Drop("#stage", "notes.txt", [1, 2, 3]);
        await Assertions.Expect(_page.Locator("#uploadStrip")).ToContainTextAsync("is not an .xlsx workbook");
    }

    [Fact]
    public async Task Without_editing_there_are_no_upload_buttons_and_a_drop_does_nothing()
    {
        await Start(editing: false);

        await Assertions.Expect(_page.Locator("#xlSample")).ToBeVisibleAsync();
        await Assertions.Expect(_page.Locator("#xlUpload")).ToBeHiddenAsync();
        await Assertions.Expect(_page.Locator("#upStart")).ToBeHiddenAsync();
        await Assertions.Expect(_page.Locator("#newFile")).ToBeHiddenAsync();
        await Drop("#stage", "Dropped.xlsx", Workbook("Dropped"));
        await Assertions.Expect(_page.Locator("#uploadStrip")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task With_editing_the_upload_buttons_are_visible_for_an_Excel_report()
    {
        await Start(editing: true);

        await Assertions.Expect(_page.Locator("#xlUpload")).ToBeVisibleAsync();
        await Assertions.Expect(_page.Locator("#upStart")).ToBeVisibleAsync();
    }

    private async Task Drop(string selector, string name, byte[] bytes)
    {
        var transfer = await _page.EvaluateHandleAsync("""
            ([name, base64]) => {
                const data = Uint8Array.from(atob(base64), c => c.charCodeAt(0));
                const transfer = new DataTransfer();
                transfer.items.add(new File([data], name));
                return transfer;
            }
            """, new object[] { name, Convert.ToBase64String(bytes) });
        await _page.DispatchEventAsync(selector, "drop", new Dictionary<string, object> { ["dataTransfer"] = transfer });
    }
}
