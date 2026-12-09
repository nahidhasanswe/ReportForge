using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace AspNet.Core.ReportForge.Pdf;

/// <summary>Owns the single Chromium process. It starts on first use and is replaced if it dies.</summary>
internal sealed class ChromiumBrowserProvider(IOptions<PlaywrightPdfOptions> options, ILogger<ChromiumBrowserProvider> logger)
    : IAsyncDisposable, IDisposable
{
    // Everything a report may load is answered by request interception, before the network. These close what
    // interception does not see (sockets opened by workers, WebRTC): the browser itself reaches nothing. The proxy
    // address is a port nothing listens on, and loopback is not exempted from it.
    private static readonly string[] Contained =
    [
        "--proxy-server=127.0.0.1:1",
        "--proxy-bypass-list=<-loopback>",
        "--force-webrtc-ip-handling-policy=disable_non_proxied_udp",
    ];

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private Task<IBrowser>? _starting;
    private readonly Lock _probe = new();
    private Task _probing = Task.CompletedTask;
    private Task _discarding = Task.CompletedTask;
    private bool _disposed;

    public async Task<IBrowser> GetAsync(CancellationToken cancellationToken)
    {
        if (_browser is { IsConnected: true } current) return current;

        Task<IBrowser> starting;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_browser is { IsConnected: true }) return _browser;
            if (_starting is null or { IsCompleted: true })
            {
                _starting = StartAsync();
                _ = _starting.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            }
            starting = _starting;
        }
        finally
        {
            _gate.Release();
        }
        // Playwright's start takes no token. A caller that gives up leaves it running for the next one.
        return await starting.WaitAsync(cancellationToken);
    }

    private async Task<IBrowser> StartAsync()
    {
        try
        {
            if (_browser is not null) logger.LogWarning("Chromium disconnected; starting a new one.");
            await CloseAsync();

            _playwright = await Playwright.CreateAsync();
            return _browser = await _playwright.Chromium.LaunchAsync(
                new() { Args = [.. Contained, .. options.Value.BrowserArguments] });
        }
        catch (Exception ex) when (ex is PlaywrightException or System.TimeoutException)
        {
            await CloseAsync();
            var hint = ex.Message.Contains("Executable doesn't exist", StringComparison.Ordinal)
                ? $" Chromium is not installed: call {nameof(ReportForgeBrowser)}.{nameof(ReportForgeBrowser.Install)}() once on this machine."
                : "";
            throw new ReportPdfException("Chromium could not be started." + hint, ex);
        }
    }

    /// <summary>
    /// Called after a render was given up on: replaces a browser that no longer answers. Callers share one check.
    /// </summary>
    public Task DiscardIfHungAsync()
    {
        lock (_probe)
        {
            if (_probing.IsCompleted) _probing = ProbeAsync();
            return _probing;
        }
    }

    private async Task ProbeAsync()
    {
        if (_browser is not { IsConnected: true } suspect || await AnswersAsync(suspect)) return;

        await _gate.WaitAsync();
        try
        {
            if (_browser != suspect) return; // already replaced
            logger.LogWarning("Chromium stopped answering; closing it.");
            // Closing a hung browser takes a while. It is let go of first, so new renders do not wait for it.
            // Every close is awaited on disposal, not only the latest.
            _discarding = Task.WhenAll(_discarding, CloseAsync());
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<bool> AnswersAsync(IBrowser browser)
    {
        async Task AskAsync() => await (await browser.NewBrowserCDPSessionAsync()).DetachAsync();
        var answer = AskAsync();
        _ = answer.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        try
        {
            await answer.WaitAsync(ProbeTimeout);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A dying browser may fail in other ways than a Playwright error; none of them is an answer.
            return false;
        }
    }

    private Task CloseAsync()
    {
        // Taken before the first wait: whoever comes next must not be handed, or have closed under them, these two.
        var (browser, playwright) = (_browser, _playwright);
        _browser = null;
        _playwright = null;
        return CloseAsync(browser, playwright);
    }

    private static async Task CloseAsync(IBrowser? browser, IPlaywright? playwright)
    {
        if (browser is not null)
        {
            try { await browser.CloseAsync().WaitAsync(CloseTimeout); }
            catch (Exception ex) when (ex is PlaywrightException or System.TimeoutException) { /* gone or hung */ }
        }
        playwright?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed) return;
            _disposed = true;
            // A browser still starting must be closed too, not left running.
            if (_starting is not null) await _starting.ContinueWith(_ => { }, TaskScheduler.Default);
            await CloseAsync();
            await _discarding.ContinueWith(_ => { }, TaskScheduler.Default);
        }
        finally
        {
            _gate.Release();
        }
    }

    // For hosts that dispose their service provider synchronously.
    public void Dispose() => Task.Run(async () => await DisposeAsync()).GetAwaiter().GetResult();
}
