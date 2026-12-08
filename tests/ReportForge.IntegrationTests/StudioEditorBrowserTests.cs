using Microsoft.Playwright;

namespace AspNet.Core.ReportForge.IntegrationTests;

/// <summary>Drives the template editor in Chromium.</summary>
public sealed class StudioEditorBrowserTests : IAsyncLifetime
{
    private StudioHost _host = null!;
    private IPlaywright _playwright = null!;
    private IBrowser _browser = null!;
    private IPage _page = null!;
    private readonly List<string> _problems = [];

    private IFrameLocator Preview => _page.FrameLocator("#sheet");
    private static LocatorAssertionsToContainTextOptions Soon => new() { Timeout = 15_000 };
    private static string Command => OperatingSystem.IsMacOS() ? "Meta+s" : "Control+s";

    public async Task InitializeAsync()
    {
        _host = await StudioHost.StartAsync(editing: true);
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync();
        _page = await _browser.NewPageAsync(new() { ViewportSize = new() { Width = 1600, Height = 900 } });
        _page.PageError += (_, error) => _problems.Add(error);
        _page.Console += (_, message) =>
        {
            // Failed requests that tests provoke on purpose (409, 422) are logged by the browser itself.
            if (message.Type is "error" or "warning" && !message.Text.StartsWith("Failed to load resource"))
                _problems.Add(message.Text);
        };
        await _page.GotoAsync(_host.Url + "/report-studio#" + Uri.EscapeDataString("Sales/Order.cshtml"));
        await Assertions.Expect(Preview.Locator("h1")).ToContainTextAsync("Order A-1", Soon);
        await Assertions.Expect(_page.Locator("#editorHost .view-lines")).ToContainTextAsync("DOCTYPE", Soon);
        await Assertions.Expect(_page.Locator("#live")).ToHaveTextAsync("live");
    }

    public async Task DisposeAsync()
    {
        await _browser.DisposeAsync();
        _playwright.Dispose();
        await _host.DisposeAsync();
        // Monaco must load cleanly, including its background workers.
        Assert.Empty(_problems);
    }

    private string Disk(string relative) => File.ReadAllText(Path.Combine(_host.Root, relative));

    /// <summary>Replaces the editor's text the way typing or pasting would.</summary>
    private async Task Replace(string text)
    {
        await _page.ClickAsync("#editorHost .view-lines");
        await _page.Keyboard.PressAsync(OperatingSystem.IsMacOS() ? "Meta+a" : "Control+a");
        await _page.Keyboard.PressAsync("Delete");
        await _page.Keyboard.InsertTextAsync(text);
    }

    private Task Open(string path) => _page.ClickAsync($"#tree button[data-path='{path}']");

    [Fact]
    public async Task Editing_a_template_and_saving_updates_the_preview()
    {
        await Replace("<h1>Typed @Model.number</h1>");
        await Assertions.Expect(_page.Locator("#fileNote")).ToContainTextAsync("unsaved");
        Assert.Contains("DOCTYPE", Disk("Sales/Order.cshtml"));

        await _page.Keyboard.PressAsync(Command);

        await Assertions.Expect(Preview.Locator("h1")).ToContainTextAsync("Typed A-1", Soon);
        Assert.Equal("<h1>Typed @Model.number</h1>", Disk("Sales/Order.cshtml"));
        await _page.WaitForTimeoutAsync(2000);   // long enough for the watcher to report the write
        await Assertions.Expect(_page.Locator("#fileNote")).ToContainTextAsync("Saved");
        await Screenshot("editor.png");
    }

    [Fact]
    public async Task Editing_a_stylesheet_keeps_previewing_the_report()
    {
        await Open("_Assets/base.css");
        await Assertions.Expect(_page.Locator("#editorHost .view-lines")).ToContainTextAsync("background", Soon);
        await Replace("h1 { color: rgb(200, 0, 0); }");
        await _page.ClickAsync("#saveFile");

        await Assertions.Expect(Preview.Locator("h1")).ToHaveCSSAsync("color", "rgb(200, 0, 0)", new() { Timeout = 15_000 });
        await Assertions.Expect(Preview.Locator("h1")).ToContainTextAsync("Order A-1");
    }

    [Fact]
    public async Task Compile_errors_are_marked_and_can_be_opened()
    {
        await Replace("<h1>ok</h1>\n@Missing\n");
        await _page.Keyboard.PressAsync(Command);

        await Assertions.Expect(_page.Locator("#error")).ToContainTextAsync("Template error", Soon);
        await Assertions.Expect(_page.Locator("#editorHost .squiggly-error").First).ToBeAttachedAsync(new() { Timeout = 10_000 });
        await _page.ClickAsync("#error button");
        await Screenshot("editor-error.png");

        await Replace("<h1>mended</h1>");
        await _page.Keyboard.PressAsync(Command);
        await Assertions.Expect(Preview.Locator("h1")).ToContainTextAsync("mended", Soon);
        await Assertions.Expect(_page.Locator("#editorHost .squiggly-error")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task A_conflict_offers_reload_or_overwrite()
    {
        await Replace("<h1>mine</h1>");
        _host.Write("Sales/Order.cshtml", "<h1>theirs</h1>");
        await Assertions.Expect(_page.Locator("#fileNote")).ToContainTextAsync("changed on disk", Soon);

        await _page.Keyboard.PressAsync(Command);   // must not overwrite by itself
        await _page.WaitForTimeoutAsync(500);
        Assert.Equal("<h1>theirs</h1>", Disk("Sales/Order.cshtml"));

        await _page.ClickAsync("#overwrite");
        await Assertions.Expect(_page.Locator("#fileNote")).ToContainTextAsync("Saved", Soon);
        Assert.Equal("<h1>mine</h1>", Disk("Sales/Order.cshtml"));

        await Replace("<h1>second</h1>");
        _host.Write("Sales/Order.cshtml", "<h1>theirs again</h1>");
        await Assertions.Expect(_page.Locator("#revert")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await _page.ClickAsync("#revert");
        await Assertions.Expect(_page.Locator("#editorHost .view-lines")).ToContainTextAsync("again");
    }

    [Fact]
    public async Task Unsaved_work_survives_switching_and_closing_asks_first()
    {
        await Replace("<h1>draft</h1>");
        await Open("Plain.cshtml");
        await Assertions.Expect(_page.Locator("#editorHost .view-lines")).ToContainTextAsync("plain");
        await _page.ClickAsync("button[data-tab='Sales/Order.cshtml']");
        await Assertions.Expect(_page.Locator("#editorHost .view-lines")).ToContainTextAsync("draft");

        await _page.ClickAsync("button[aria-label='Close Sales/Order.cshtml']");
        await Assertions.Expect(_page.Locator("#discard")).ToBeVisibleAsync();
        await _page.ClickAsync("#keep");
        await Assertions.Expect(_page.Locator("button[data-tab='Sales/Order.cshtml']")).ToBeVisibleAsync();
        await _page.ClickAsync("button[aria-label='Close Sales/Order.cshtml']");
        await _page.ClickAsync("#discard");
        await Assertions.Expect(_page.Locator("button[data-tab='Sales/Order.cshtml']")).ToHaveCountAsync(0);
        Assert.Contains("DOCTYPE", Disk("Sales/Order.cshtml"));
    }

    [Fact]
    public async Task A_new_report_can_be_created_and_previewed()
    {
        await _page.ClickAsync("#newStart");
        await _page.FillAsync("#newPath", "Plain.cshtml");
        await _page.ClickAsync("#newCreate");
        await Assertions.Expect(_page.Locator("#newNote")).ToContainTextAsync("already exists");

        await _page.FillAsync("#newPath", "Hr/Letter.cshtml");
        await _page.ClickAsync("#newCreate");

        await Assertions.Expect(Preview.Locator("h1")).ToContainTextAsync("New report", Soon);
        await Assertions.Expect(_page.Locator("button[data-tab='Hr/Letter.cshtml']")).ToBeVisibleAsync();
        Assert.True(File.Exists(Path.Combine(_host.Root, "Hr", "Letter.cshtml")));
    }

    [Fact]
    public async Task Format_keeps_numbers_as_written_and_the_saved_note_stays()
    {
        await _page.FillAsync("#json", """{"number":"x","price":25.00,"big":12345678901234567890,"e":[],"s":"a, {b}: \" c"}""");
        await _page.ClickAsync("#format");

        await Assertions.Expect(_page.Locator("#json")).ToHaveValueAsync("""
            {
              "number": "x",
              "price": 25.00,
              "big": 12345678901234567890,
              "e": [],
              "s": "a, {b}: \" c"
            }

            """.ReplaceLineEndings("\n"));

        await _page.ClickAsync("#save");
        await Assertions.Expect(_page.Locator("#jsonNote")).ToHaveTextAsync("Saved to disk");
        await _page.WaitForTimeoutAsync(2000);   // long enough for the watcher to report the write
        await Assertions.Expect(_page.Locator("#jsonNote")).ToHaveTextAsync("Saved to disk");
        Assert.Contains("25.00", Disk("Sales/Order.sample.json"));
    }

    [Theory]
    [InlineData("@@page { size: 80mm 200mm; margin: 4mm }", "Auto (80mm)", 302)]
    [InlineData("@@page { size: A4 landscape }", "Auto (A4 landscape)", 1123)]
    [InlineData("", "Auto (A4)", 794)]
    public async Task Paper_size_follows_the_css(string css, string label, int width)
    {
        _host.Write("Sized.cshtml", $"<style>{css}</style><h1>sized</h1>");
        await _page.ClickAsync("#tree button[data-path='Sized.cshtml']", new() { Timeout = 15_000 });
        await Assertions.Expect(Preview.Locator("h1")).ToContainTextAsync("sized", Soon);

        await Assertions.Expect(_page.Locator("#paper option").First).ToHaveTextAsync(label);
        // Fitted by default, so the sheet never overflows the pane.
        var overflow = await _page.Locator("#stage").EvaluateAsync<int>("e => e.scrollWidth - e.clientWidth");
        Assert.True(overflow <= 0, $"The preview overflows by {overflow}px");
        await _page.SelectOptionAsync("#zoom", "1");
        var actual = await _page.Locator("#sheet").EvaluateAsync<double>("e => e.getBoundingClientRect().width");
        Assert.InRange(actual, width - 2, width + 2);
    }

    private Task Screenshot(string name) =>
        Environment.GetEnvironmentVariable("REPORTFORGE_SCREENSHOTS") is { } folder
            ? _page.ScreenshotAsync(new() { Path = Path.Combine(folder, name) })
            : Task.CompletedTask;
}
