using System.Diagnostics;
using Microsoft.Playwright;

namespace AspNet.Core.ReportForge.IntegrationTests;

/// <summary>Drives the real studio page in Chromium.</summary>
public sealed class StudioBrowserTests : IAsyncLifetime
{
    private StudioHost _host = null!;
    private IPlaywright _playwright = null!;
    private IBrowser _browser = null!;
    private IPage _page = null!;
    private readonly List<string> _errors = [];

    private IFrameLocator Preview => _page.FrameLocator("#sheet");
    private static LocatorAssertionsToContainTextOptions Soon => new() { Timeout = 10_000 };

    public async Task InitializeAsync()
    {
        _host = await StudioHost.StartAsync();
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync();
        _page = await _browser.NewPageAsync(new() { ViewportSize = new() { Width = 1400, Height = 900 } });
        _page.PageError += (_, error) => _errors.Add(error);
        await _page.GotoAsync(_host.Url + "/report-studio");
        await _page.ClickAsync("button[data-path='Sales/Order.cshtml']");
        await Assertions.Expect(Preview.Locator("h1")).ToContainTextAsync("Order A-1", Soon);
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
    public async Task Preview_loads_styles_and_follows_edits_on_disk_and_in_the_editor()
    {
        await Assertions.Expect(Preview.Locator("h1")).ToHaveCSSAsync("color", "rgb(0, 90, 160)");
        await Screenshot("studio-html.png");

        var clock = Stopwatch.StartNew();
        _host.Write("_Assets/base.css", "h1 { color: rgb(200, 0, 0) }");
        await Assertions.Expect(Preview.Locator("h1")).ToHaveCSSAsync("color", "rgb(200, 0, 0)", new() { Timeout = 10_000 });
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"CSS refresh took {clock.Elapsed}");

        _host.Write("Sales/Order.cshtml", "<h1>Edited @Model.number</h1>");
        await Assertions.Expect(Preview.Locator("h1")).ToContainTextAsync("Edited A-1", Soon);

        await _page.FillAsync("#json", """{ "number": "Z-9" }""");
        await Assertions.Expect(Preview.Locator("h1")).ToContainTextAsync("Edited Z-9", Soon);
    }

    [Fact]
    public async Task Sample_is_saved_and_unsaved_edits_survive_changes_on_disk()
    {
        await _page.FillAsync("#json", """{"number":"MINE"}""");
        _host.Write("Sales/Order.sample.json", """{"number":"THEIRS"}""");
        await Assertions.Expect(_page.Locator("#reload")).ToBeVisibleAsync(new() { Timeout = 10_000 });
        await Assertions.Expect(_page.Locator("#json")).ToHaveValueAsync("""{"number":"MINE"}""");

        // The first save says what happened and writes nothing; saving again is the decision to overwrite.
        await _page.ClickAsync("#save");
        await Assertions.Expect(_page.Locator("#jsonNote")).ToContainTextAsync("changed on disk", Soon);
        Assert.Equal("""{"number":"THEIRS"}""", File.ReadAllText(Path.Combine(_host.Root, "Sales", "Order.sample.json")));

        await _page.ClickAsync("#save");
        await Assertions.Expect(_page.Locator("#jsonNote")).ToHaveTextAsync("Saved to disk", new() { Timeout = 10_000 });
        Assert.Equal("""{"number":"MINE"}""", File.ReadAllText(Path.Combine(_host.Root, "Sales", "Order.sample.json")));
    }

    [Fact]
    public async Task A_malformed_address_fragment_does_not_stop_the_studio_loading()
    {
        var page = await _browser.NewPageAsync();
        var errors = new List<string>();
        page.PageError += (_, error) => errors.Add(error);

        await page.GotoAsync(_host.Url + "/report-studio#%");

        await Assertions.Expect(page.Locator("button[data-path='Plain.cshtml']")).ToBeVisibleAsync(new() { Timeout = 10_000 });
        Assert.Empty(errors);
    }

    [Fact]
    public async Task A_failed_save_of_a_report_the_user_has_left_is_shown_when_they_return()
    {
        var arrive = new TaskCompletionSource();
        await _page.RouteAsync("**/api/save-sample", async route =>
        {
            await arrive.Task;
            await route.FulfillAsync(new() { Status = 500, ContentType = "application/json", Body = """{"message":"disk full"}""" });
        });
        await _page.FillAsync("#json", """{"number":"MINE"}""");
        await _page.ClickAsync("#save");
        await _page.ClickAsync("button[data-path='Plain.cshtml']");
        await Assertions.Expect(_page.Locator("#samplePath")).ToContainTextAsync("Plain", Soon);

        arrive.SetResult();

        await Assertions.Expect(_page.Locator("button[data-path='Sales/Order.cshtml'] .badge")).ToContainTextAsync("failed", Soon);
        await _page.ClickAsync("button[data-path='Sales/Order.cshtml']");
        await Assertions.Expect(_page.Locator("#jsonNote")).ToContainTextAsync("disk full", Soon);
        await Assertions.Expect(_page.Locator("#json")).ToHaveValueAsync("""{"number":"MINE"}""");
    }

    [Fact]
    public async Task A_failed_procedure_run_of_a_report_the_user_has_left_is_shown_when_they_return()
    {
        var arrive = new TaskCompletionSource();
        await _page.RouteAsync("**/api/sp?report=*", route => route.FulfillAsync(new()
        {
            ContentType = "application/json", Body = """{"available":true,"procedure":"dbo.P","parameters":"{}"}""",
        }));
        await _page.RouteAsync("**/api/sp/run", async route =>
        {
            await arrive.Task;
            await route.FulfillAsync(new() { Status = 500, ContentType = "application/json", Body = """{"message":"no database"}""" });
        });
        await _page.ClickAsync("button[data-path='Plain.cshtml']");
        await _page.ClickAsync("button[data-path='Sales/Order.cshtml']");
        await Assertions.Expect(_page.Locator("#spRun")).ToBeEnabledAsync(new() { Timeout = 10_000 });
        await _page.ClickAsync("#spRun");
        await _page.ClickAsync("button[data-path='Plain.cshtml']");
        await Assertions.Expect(_page.Locator("#samplePath")).ToContainTextAsync("Plain", Soon);

        arrive.SetResult();

        await Assertions.Expect(_page.Locator("button[data-path='Sales/Order.cshtml'] .badge")).ToContainTextAsync("failed", Soon);
        await _page.ClickAsync("button[data-path='Sales/Order.cshtml']");
        await Assertions.Expect(_page.Locator("#jsonNote")).ToContainTextAsync("no database", Soon);
    }

    [Fact]
    public async Task Typing_while_a_sample_is_being_saved_is_kept()
    {
        var arrive = new TaskCompletionSource();
        await _page.RouteAsync("**/api/save-sample", async route =>
        {
            await arrive.Task;
            await route.ContinueAsync();
        });
        await _page.FillAsync("#json", """{"number":"FIRST"}""");
        await _page.ClickAsync("#save");
        await _page.FillAsync("#json", """{"number":"SECOND"}""");
        arrive.SetResult();

        await Assertions.Expect(_page.Locator("#jsonNote")).ToContainTextAsync("unsaved changes", Soon);
        await Task.Delay(1000);
        await Assertions.Expect(_page.Locator("#json")).ToHaveValueAsync("""{"number":"SECOND"}""");
        Assert.Contains("FIRST", File.ReadAllText(Path.Combine(_host.Root, "Sales", "Order.sample.json")));
    }

    [Fact]
    public async Task Saving_while_another_report_is_loading_writes_nothing()
    {
        var arrive = new TaskCompletionSource();
        await _page.RouteAsync("**/api/sample?report=Plain.cshtml", async route =>
        {
            await arrive.Task;
            await route.ContinueAsync();
        });

        await _page.ClickAsync("button[data-path='Plain.cshtml']");
        await _page.Keyboard.PressAsync("ControlOrMeta+s");
        await Assertions.Expect(_page.Locator("#save")).ToBeDisabledAsync();
        await Assertions.Expect(_page.Locator("#json")).ToBeDisabledAsync();
        await Task.Delay(500);

        Assert.False(File.Exists(Path.Combine(_host.Root, "Plain.sample.json")));
        arrive.SetResult();
        await Assertions.Expect(_page.Locator("#json")).ToHaveValueAsync("{}", new() { Timeout = 10_000 });
    }

    [Fact]
    public async Task Errors_show_in_an_overlay_and_clear_when_fixed()
    {
        _host.Write("Sales/Order.cshtml", "<h1>@Missing</h1>");
        await Assertions.Expect(_page.Locator("#error")).ToContainTextAsync("Template error", Soon);
        await Screenshot("studio-error.png");

        _host.Write("Sales/Order.cshtml", "<h1>fixed</h1>");
        await Assertions.Expect(_page.Locator("#error")).ToBeHiddenAsync(new() { Timeout = 10_000 });
        await Assertions.Expect(Preview.Locator("h1")).ToContainTextAsync("fixed", Soon);
    }

    [Fact]
    public async Task New_reports_appear_pdf_mode_works_and_report_scripts_never_run()
    {
        _host.Write("Evil.cshtml", "<h1>safe</h1><script>parent.document.title = 'owned'</script><img src=x onerror=\"parent.document.title='owned'\">");
        await _page.ClickAsync("button[data-path='Evil.cshtml']", new() { Timeout = 10_000 });
        await Assertions.Expect(Preview.Locator("h1")).ToContainTextAsync("safe", Soon);
        Assert.Equal("ReportForge Studio", await _page.TitleAsync());
        // The sandbox reports the blocked script to the console, not as a page error.

        await _page.ClickAsync("#modePdf");
        await Assertions.Expect(_page.Locator("#status")).ToContainTextAsync("Rendered", new() { Timeout = 20_000 });
        Assert.StartsWith("blob:", await _page.Locator("#pdf").GetAttributeAsync("src"));

        var download = await _page.RunAndWaitForDownloadAsync(() => _page.ClickAsync("#download"));
        Assert.Equal("Evil.pdf", download.SuggestedFilename);
    }

    private Task Screenshot(string name) =>
        Environment.GetEnvironmentVariable("REPORTFORGE_SCREENSHOTS") is { } folder
            ? _page.ScreenshotAsync(new() { Path = Path.Combine(folder, name) })
            : Task.CompletedTask;
}
