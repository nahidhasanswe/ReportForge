using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using AspNet.Core.ReportForge.Pdf;

namespace AspNet.Core.ReportForge.IntegrationTests;

public sealed class BrowserRecoveryTests
{
    /// <summary>Crashes this test's own browser process through the DevTools protocol.</summary>
    private static async Task<IBrowser> CrashAsync(PdfHost host)
    {
        var browser = await host.Services.GetRequiredService<ChromiumBrowserProvider>().GetAsync(default);
        var disconnected = new TaskCompletionSource();
        browser.Disconnected += (_, _) => disconnected.TrySetResult();
        var session = await browser.NewBrowserCDPSessionAsync();
        _ = session.SendAsync("Browser.crash").ContinueWith(t => t.Exception);
        await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(10));
        return browser;
    }

    [Fact]
    public async Task Waiting_for_the_browser_to_start_can_be_cancelled()
    {
        await using var host = new PdfHost();
        var provider = host.Services.GetRequiredService<ChromiumBrowserProvider>();
        using var soon = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.GetAsync(soon.Token));

        // The start carries on, and the next caller gets that browser.
        Assert.True((await provider.GetAsync(default)).IsConnected);
    }

    [Fact]
    public async Task A_new_browser_replaces_a_crashed_one()
    {
        await using var host = new PdfHost();
        host.Write("Ok.cshtml", "<p>fine</p>");
        await host.Engine.RenderPdfAsync("Ok.cshtml");

        var crashed = await CrashAsync(host);
        var pdf = await host.Engine.RenderPdfAsync("Ok.cshtml");

        Assert.False(crashed.IsConnected);
        Assert.NotEmpty(pdf);
        Assert.Contains(host.Logs, m => m.Contains("starting a new one"));
    }

    [Fact]
    public async Task A_crash_at_any_moment_early_in_a_render_neither_hangs_nor_fails_it()
    {
        await using var host = new PdfHost();
        host.Write("Ok.cshtml", "<p>fine</p>");
        var provider = host.Services.GetRequiredService<ChromiumBrowserProvider>();

        // While a page is being opened, Playwright can leave a call unanswered or throw something unrelated.
        for (var delay = 0; delay <= 33; delay += 3)
        {
            await host.Engine.RenderPdfAsync("Ok.cshtml");
            var browser = await provider.GetAsync(default);
            var session = await browser.NewBrowserCDPSessionAsync();
            var render = Task.Run(() => host.Engine.RenderPdfAsync("Ok.cshtml"));
            await Task.Delay(delay);
            _ = session.SendAsync("Browser.crash").ContinueWith(t => t.Exception);

            // Well inside the 30 second PDF timeout, which used to be what ended it.
            Assert.NotEmpty(await render.WaitAsync(TimeSpan.FromSeconds(20)));
            for (var wait = 0; wait < 250 && browser.IsConnected; wait++) await Task.Delay(20);
            Assert.False(browser.IsConnected);
        }
    }

    [Fact]
    public async Task A_render_interrupted_by_a_crash_is_retried()
    {
        await using var host = new PdfHost();
        // Holds the render open until the script's timer fires, long enough to crash underneath it.
        host.Write("Slow.cshtml", "<script>setTimeout(() => document.body.insertAdjacentHTML('beforeend', '<i id=done>done</i>'), 3000)</script>");

        var render = host.Engine.RenderPdfAsync("Slow.cshtml",
            options: new() { EnableJavaScript = true, WaitForSelector = "#done" });
        await Task.Delay(1500);
        Assert.False(render.IsCompleted);
        await CrashAsync(host);

        Assert.NotEmpty(await render);
        Assert.Contains(host.Logs, m => m.Contains("retrying"));
    }
}
