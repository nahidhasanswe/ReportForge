using Microsoft.Playwright;

namespace AspNet.Core.ReportForge.IntegrationTests;

/// <summary>What the studio does with sample data when requests are slow, fail or meet a change on disk.</summary>
public sealed class StudioSampleStateTests : IAsyncLifetime
{
    private StudioHost _host = null!;
    private IPlaywright _playwright = null!;
    private IBrowser _browser = null!;
    private IPage _page = null!;
    private readonly List<string> _errors = [];

    private static LocatorAssertionsToContainTextOptions Soon => new() { Timeout = 10_000 };
    private ILocator Json => _page.Locator("#json");
    private ILocator Note => _page.Locator("#jsonNote");
    private string OrderFile => Path.Combine(_host.Root, "Sales", "Order.sample.json");

    public async Task InitializeAsync()
    {
        _host = await StudioHost.StartAsync();
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync();
        _page = await _browser.NewPageAsync(new() { ViewportSize = new() { Width = 1400, Height = 900 } });
        _page.PageError += (_, error) => _errors.Add(error);
        await _page.GotoAsync(_host.Url + "/report-studio");
        await Open("Sales/Order.cshtml");
        await Assertions.Expect(_page.Locator("#live")).ToHaveTextAsync("live");
    }

    public async Task DisposeAsync()
    {
        await _browser.DisposeAsync();
        _playwright.Dispose();
        await _host.DisposeAsync();
        Assert.Empty(_errors);
    }

    private async Task Open(string report)
    {
        await _page.ClickAsync($"button[data-path='{report}']");
        await Assertions.Expect(_page.Locator("#status")).ToContainTextAsync("Rendered", Soon);
        await Assertions.Expect(Json).ToBeEnabledAsync();
    }

    [Fact]
    public async Task Saving_again_before_the_first_save_has_answered_is_not_a_conflict()
    {
        var arrive = new TaskCompletionSource();
        await _page.RouteAsync("**/api/save-sample", async route =>
        {
            await arrive.Task;
            await route.ContinueAsync();
        });
        await Json.FillAsync("""{"number":"FIRST"}""");
        await _page.ClickAsync("#save");
        await Json.FillAsync("""{"number":"SECOND"}""");
        await _page.ClickAsync("#save");
        arrive.SetResult();

        await Assertions.Expect(Note).ToHaveTextAsync("Saved to disk", new() { Timeout = 10_000 });
        Assert.Contains("SECOND", File.ReadAllText(OrderFile));
    }

    [Fact]
    public async Task A_reload_that_fails_keeps_the_text_as_a_draft()
    {
        await Json.FillAsync("""{"number":"MINE"}""");
        File.WriteAllText(OrderFile, """{"number":"THEIRS"}""");
        await _page.ClickAsync("#save");
        await Assertions.Expect(Note).ToContainTextAsync("changed on disk", Soon);

        await _page.RouteAsync("**/api/sample?*", route => route.FulfillAsync(
            new() { Status = 500, Body = "{\"error\":\"down\"}", ContentType = "application/json" }));
        await _page.ClickAsync("#reload");
        await Task.Delay(500);
        await _page.UnrouteAsync("**/api/sample?*");
        // The file changes once more: what is in the box must not be replaced, as it was never given up.
        File.WriteAllText(OrderFile, """{"number":"THEIRS-2"}""");
        await Assertions.Expect(Note).ToContainTextAsync("changed on disk", Soon);
        await Task.Delay(1500);

        Assert.Equal("""{"number":"MINE"}""", await Json.InputValueAsync());
        Assert.Equal("""{"number":"THEIRS-2"}""", File.ReadAllText(OrderFile));
        await Assertions.Expect(_page.Locator("#reload")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task A_double_click_does_not_overwrite_a_change_the_warning_did_not_mention()
    {
        await Json.FillAsync("""{"number":"MINE"}""");
        File.WriteAllText(OrderFile, """{"number":"THEIRS"}""");
        await _page.ClickAsync("#save");
        await Assertions.Expect(Note).ToContainTextAsync("changed on disk", Soon);

        File.WriteAllText(OrderFile, """{"number":"NEWER"}""");
        await _page.DblClickAsync("#save");
        await Task.Delay(1500);

        Assert.Equal("""{"number":"NEWER"}""", File.ReadAllText(OrderFile));
        await Assertions.Expect(Note).ToContainTextAsync("changed on disk");
    }

    [Fact]
    public async Task A_second_conflict_does_not_hide_the_first()
    {
        await Json.FillAsync("""{"number":"MINE"}""");
        File.WriteAllText(OrderFile, """{"number":"THEIRS"}""");
        await _page.ClickAsync("#save");
        await Assertions.Expect(Note).ToContainTextAsync("changed on disk", Soon);

        await Open("Plain.cshtml");
        await Json.FillAsync("""{"a":1}""");
        File.WriteAllText(Path.Combine(_host.Root, "Plain.sample.json"), """{"a":2}""");
        await _page.ClickAsync("#save");
        await Assertions.Expect(Note).ToContainTextAsync("changed on disk", Soon);

        await _page.ClickAsync("button[data-path='Sales/Order.cshtml']");
        await Assertions.Expect(Json).ToHaveValueAsync("""{"number":"MINE"}""");
        await Assertions.Expect(Note).ToContainTextAsync("changed on disk", Soon);
    }

    [Fact]
    public async Task A_failed_refresh_keeps_what_is_in_the_box()
    {
        await Json.FillAsync("""{"number":"UNSAVED"}""");
        await _page.RouteAsync("**/api/sample?**", route => route.FulfillAsync(new() { Status = 500, Body = "busy" }));
        _host.Write("Sales/Order.cshtml", "<h1>Changed @Model.number</h1>");
        await Assertions.Expect(Note).ToContainTextAsync("busy", Soon);

        await Assertions.Expect(Json).ToHaveValueAsync("""{"number":"UNSAVED"}""");
        await Assertions.Expect(Json).ToBeEnabledAsync();
    }

    [Fact]
    public async Task Refresh_loads_a_sample_that_failed_to_load()
    {
        var failing = true;
        await _page.RouteAsync("**/api/sample?report=Plain.cshtml", route =>
            failing ? route.FulfillAsync(new() { Status = 500, Body = "busy" }) : route.ContinueAsync());
        await _page.ClickAsync("button[data-path='Plain.cshtml']");
        await Assertions.Expect(_page.Locator("#error")).ToContainTextAsync("busy", Soon);
        await Assertions.Expect(Json).ToBeDisabledAsync();

        failing = false;
        await _page.ClickAsync("#refresh");

        await Assertions.Expect(Json).ToBeEnabledAsync(new() { Timeout = 10_000 });
        await Assertions.Expect(Json).ToHaveValueAsync("{}");
    }

    [Fact]
    public async Task A_late_preview_of_the_previous_report_does_not_hide_the_new_ones_error()
    {
        var arrive = new TaskCompletionSource();
        await _page.RouteAsync("**/api/render", async route =>
        {
            await arrive.Task;
            try { await route.ContinueAsync(); }
            catch (PlaywrightException) { /* the page gave up on it, as it should */ }
        });
        await _page.RouteAsync("**/api/sample?report=Plain.cshtml",
            route => route.FulfillAsync(new() { Status = 500, Body = "busy" }));
        await _page.ClickAsync("#refresh");
        await _page.ClickAsync("button[data-path='Plain.cshtml']");
        await Assertions.Expect(_page.Locator("#error")).ToContainTextAsync("busy", Soon);

        arrive.SetResult();
        await Task.Delay(1500);

        await Assertions.Expect(_page.Locator("#error")).ToContainTextAsync("busy");
        await Assertions.Expect(_page.Locator("#samplePath")).Not.ToContainTextAsync("Order");
    }

    [Fact]
    public async Task A_procedure_cannot_be_run_until_the_sample_has_loaded()
    {
        var arrive = new TaskCompletionSource();
        await _page.RouteAsync("**/api/sp?report=Plain.cshtml", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = """{"available":true,"procedure":"dbo.p","parameters":"{}"}""",
        }));
        await _page.RouteAsync("**/api/sample?report=Plain.cshtml", async route =>
        {
            await arrive.Task;
            await route.ContinueAsync();
        });
        await _page.ClickAsync("button[data-path='Plain.cshtml']");

        await Assertions.Expect(_page.Locator("#spRun")).ToBeVisibleAsync();
        await Assertions.Expect(_page.Locator("#spRun")).ToBeDisabledAsync();
        arrive.SetResult();
        await Assertions.Expect(_page.Locator("#spRun")).ToBeEnabledAsync(new() { Timeout = 10_000 });
    }
}
