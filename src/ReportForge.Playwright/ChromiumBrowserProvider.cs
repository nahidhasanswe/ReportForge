using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace AspNet.Core.ReportForge.Pdf;

/// <summary>Owns the single Chromium process. It starts on first use and is replaced if it dies.</summary>
internal sealed class ChromiumBrowserProvider(IOptions<PlaywrightPdfOptions> options, ILogger<ChromiumBrowserProvider> logger)
    : IAsyncDisposable, IDisposable
{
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
            _browser = await _playwright.Chromium.LaunchAsync(new() { Args = options.Value.BrowserArguments });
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

    private async Task CloseAsync()
    {
        if (_browser is not null)
        {
            try { await _browser.CloseAsync(); }
            catch (PlaywrightException) { /* already gone */ }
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
