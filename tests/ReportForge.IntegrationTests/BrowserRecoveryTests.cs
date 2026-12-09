using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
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

    /// <summary>Every process of the browser (main, GPU, network service, renderers) and the driver that started it.</summary>
    private sealed record Family(int Browser, int Driver, int[] All)
    {
        public static async Task<Family> OfAsync(IBrowser browser)
        {
            var session = await browser.NewBrowserCDPSessionAsync();
            var info = (await session.SendAsync("SystemInfo.getProcessInfo"))!.Value.GetProperty("processInfo");
            var all = info.EnumerateArray().Select(p => p.GetProperty("id").GetInt32()).ToArray();
            var main = info.EnumerateArray().First(p => p.GetProperty("type").GetString() == "browser").GetProperty("id").GetInt32();
            var driver = ParentOf(main);
            return new Family(main, driver, [.. all, driver]);
        }

        public void Freeze() => Signal("-STOP", Browser);

        /// <summary>The safety net: only ever after the assertion that nothing was left.</summary>
        public void KillWhatIsLeft()
        {
            foreach (var pid in All.Where(pid => State(pid) is not null)) Signal("-KILL", pid);
        }

        public async Task<bool> GoneAsync(TimeSpan within)
        {
            for (var deadline = Stopwatch.StartNew(); deadline.Elapsed < within; await Task.Delay(50))
                if (All.All(pid => State(pid) is null)) return true;
            return All.All(pid => State(pid) is null);
        }

        public string Left() => string.Join(", ", All.Select(pid => $"{pid}:{State(pid)}").Where(x => !x.EndsWith(':')));
    }

    private static void Signal(string name, int pid) => Process.Start("kill", [name, pid.ToString()]).WaitForExit();

    /// <summary>The process state letters of ps, or null when there is no such process (or a zombie).</summary>
    private static string? State(int pid)
    {
        using var ps = Process.Start(new ProcessStartInfo("ps", ["-o", "stat=", "-p", pid.ToString()]) { RedirectStandardOutput = true })!;
        var text = ps.StandardOutput.ReadToEnd().Trim();
        ps.WaitForExit();
        return text.Length == 0 || text.StartsWith('Z') ? null : text;
    }

    private static int ParentOf(int pid)
    {
        using var ps = Process.Start(new ProcessStartInfo("ps", ["-o", "ppid=", "-p", pid.ToString()]) { RedirectStandardOutput = true })!;
        var text = ps.StandardOutput.ReadToEnd().Trim();
        ps.WaitForExit();
        return int.Parse(text);
    }

    private static async Task<Family> StartedAsync(PdfHost host)
    {
        host.Write("Ok.cshtml", "<p>fine</p>");
        await host.Engine.RenderPdfAsync("Ok.cshtml");
        return await Family.OfAsync(await host.Services.GetRequiredService<ChromiumBrowserProvider>().GetAsync(default));
    }

    [Fact]
    public async Task A_frozen_browser_and_its_driver_do_not_outlive_their_replacement()
    {
        if (OperatingSystem.IsWindows()) return; // needs SIGSTOP and ps
        await using var host = new PdfHost();
        var old = await StartedAsync(host);
        Assert.NotNull(State(old.Driver));

        old.Freeze();
        try
        {
            var quick = new PdfRenderOptions { Timeout = TimeSpan.FromSeconds(3) };
            byte[]? pdf = null;
            for (var attempt = 0; attempt < 6 && pdf is null; attempt++)
            {
                try { pdf = await host.Engine.RenderPdfAsync("Ok.cshtml", null, quick); }
                catch (ReportPdfException) { await Task.Delay(1000); }
            }
            Assert.NotNull(pdf);

            // Nothing here kills them: the library must have.
            Assert.True(await old.GoneAsync(TimeSpan.FromSeconds(2)), $"still there: {old.Left()}");
        }
        finally
        {
            old.KillWhatIsLeft();
        }
    }

    [Fact]
    public async Task A_frozen_browser_and_its_driver_are_ended_as_soon_as_it_is_given_up_on()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var provider = Provider(TimeSpan.FromMilliseconds(300));
        var old = await Family.OfAsync(await provider.GetAsync(default));

        old.Freeze();
        try
        {
            await provider.DiscardIfHungAsync();

            // Well before Playwright's own timeouts (the close alone waits 5 seconds). Nothing here kills them.
            Assert.True(await old.GoneAsync(TimeSpan.FromSeconds(2)), $"still there: {old.Left()}");
        }
        finally
        {
            old.KillWhatIsLeft();
        }
    }

    [Fact]
    public async Task A_frozen_browser_does_not_outlive_callers_giving_up()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var host = new PdfHost();
        var old = await StartedAsync(host);

        old.Freeze();
        try
        {
            byte[]? pdf = null;
            for (var attempt = 0; attempt < 6 && pdf is null; attempt++)
            {
                using var impatient = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try { pdf = await host.Engine.RenderPdfAsync("Ok.cshtml", null, cancellationToken: impatient.Token); }
                catch (OperationCanceledException) { await Task.Delay(1000); }
            }
            Assert.NotNull(pdf);

            Assert.True(await old.GoneAsync(TimeSpan.FromSeconds(2)), $"still there: {old.Left()}");
        }
        finally
        {
            old.KillWhatIsLeft();
        }
    }

    [Fact]
    public async Task No_browser_or_driver_is_left_after_the_host_is_disposed()
    {
        if (OperatingSystem.IsWindows()) return;
        Family family;
        await using (var host = new PdfHost()) family = await StartedAsync(host);

        try { Assert.True(await family.GoneAsync(TimeSpan.FromSeconds(20)), $"left behind: {family.Left()}"); }
        finally { family.KillWhatIsLeft(); }
    }

    [Fact]
    public async Task A_frozen_browser_does_not_survive_the_host_either()
    {
        if (OperatingSystem.IsWindows()) return;
        Family family;
        await using (var host = new PdfHost())
        {
            family = await StartedAsync(host);
            family.Freeze();
        }

        try { Assert.True(await family.GoneAsync(TimeSpan.FromSeconds(20)), $"left behind: {family.Left()}"); }
        finally { family.KillWhatIsLeft(); }
    }

    private static ChromiumBrowserProvider Provider(TimeSpan probe, Func<IBrowser, Task>? ask = null,
        Func<Task<IPlaywright>>? create = null) =>
        new(Options.Create(new PlaywrightPdfOptions()), NullLogger<ChromiumBrowserProvider>.Instance)
        {
            ProbeTimeout = probe,
            Ask = ask ?? (async browser => await (await browser.NewBrowserCDPSessionAsync()).DetachAsync()),
            CreatePlaywright = create ?? Playwright.CreateAsync,
        };

    [Fact]
    public async Task A_probe_that_is_only_slow_once_does_not_discard_a_healthy_browser()
    {
        var asked = 0;
        await using var provider = Provider(TimeSpan.FromMilliseconds(300), async browser =>
        {
            if (Interlocked.Increment(ref asked) == 1) await Task.Delay(1500); // a busy machine
            await (await browser.NewBrowserCDPSessionAsync()).DetachAsync();
        });
        var browser = await provider.GetAsync(default);

        await provider.DiscardIfHungAsync();

        Assert.Equal(2, asked);
        Assert.Same(browser, await provider.GetAsync(default));
        Assert.True(browser.IsConnected);
    }

    [Fact]
    public async Task A_browser_that_never_answers_is_still_discarded()
    {
        await using var provider = Provider(TimeSpan.FromMilliseconds(200), _ => Task.Delay(TimeSpan.FromMinutes(1)));
        var browser = await provider.GetAsync(default);

        await provider.DiscardIfHungAsync();

        Assert.NotSame(browser, await provider.GetAsync(default));
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(InvalidOperationException))]
    public async Task Any_failure_to_start_is_reported_as_one_with_the_install_hint(Type failure)
    {
        await using var provider = Provider(TimeSpan.FromSeconds(3),
            create: () => Task.FromException<IPlaywright>((Exception)Activator.CreateInstance(failure, "driver missing")!));

        var ex = await Assert.ThrowsAsync<ReportPdfException>(() => provider.GetAsync(default));

        Assert.Contains("Install", ex.Message);
        Assert.Contains("driver missing", ex.Message);
        Assert.IsType(failure, ex.InnerException);
    }
}
