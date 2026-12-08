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
    private bool _disposed;

    public async Task<IBrowser> GetAsync(CancellationToken cancellationToken)
    {
        if (_browser is { IsConnected: true } current) return current;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_browser is { IsConnected: true }) return _browser;

            if (_browser is not null) logger.LogWarning("Chromium disconnected; starting a new one.");
            await CloseAsync();

            _playwright = await Playwright.CreateAsync();
            _browser = await _playwright.Chromium.LaunchAsync(new() { Args = [.. Contained, .. options.Value.BrowserArguments] });
            return _browser;
        }
        catch (PlaywrightException ex)
        {
            await CloseAsync();
            var hint = ex.Message.Contains("Executable doesn't exist", StringComparison.Ordinal)
                ? $" Chromium is not installed: call {nameof(ReportForgeBrowser)}.{nameof(ReportForgeBrowser.Install)}() once on this machine."
                : "";
            throw new ReportPdfException("Chromium could not be started." + hint, ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Called after a render ran out of time: closes a browser that no longer answers.</summary>
    public async Task DiscardIfHungAsync()
    {
        if (_browser is not { IsConnected: true } suspect || await AnswersAsync(suspect)) return;

        await _gate.WaitAsync();
        try
        {
            if (_browser != suspect) return; // already replaced
            logger.LogWarning("Chromium stopped answering; closing it.");
            await CloseAsync();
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
        catch (Exception ex) when (ex is PlaywrightException or System.TimeoutException)
        {
            return false;
        }
    }

    private async Task CloseAsync()
    {
        if (_browser is not null)
        {
            try { await _browser.CloseAsync().WaitAsync(CloseTimeout); }
            catch (Exception ex) when (ex is PlaywrightException or System.TimeoutException) { /* gone or hung */ }
            _browser = null;
        }
        _playwright?.Dispose();
        _playwright = null;
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed) return;
            _disposed = true;
            await CloseAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    // For hosts that dispose their service provider synchronously.
    public void Dispose() => Task.Run(async () => await DisposeAsync()).GetAwaiter().GetResult();
}
