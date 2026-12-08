using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace ReportForge.Pdf;

/// <summary>
/// Prints HTML with Chromium. The document and its assets are served from a virtual origin by
/// intercepting requests, so nothing listens on the network and no file:// access is needed.
/// </summary>
internal sealed class PlaywrightPdfConverter(
    ChromiumBrowserProvider browsers,
    IReportAssetProvider assets,
    IOptions<ReportForgeOptions> options,
    ILogger<PlaywrightPdfConverter> logger) : IPdfConverter, IDisposable
{
    private const string Host = "reportforge.local";
    private const string DocumentName = "__report__.html";
    private const int MaxRedirects = 5;

    private readonly ReportForgeOptions _options = options.Value;
    private readonly SemaphoreSlim _slots = new(options.Value.MaxConcurrentPdfRenders);

    public async Task<byte[]> ConvertAsync(PdfConversionRequest request, CancellationToken cancellationToken = default)
    {
        await using var pdf = await PrintToFileAsync(request, cancellationToken);
        var bytes = new byte[pdf.Length];
        await pdf.ReadExactlyAsync(bytes, cancellationToken);
        return bytes;
    }

    public async Task ConvertToStreamAsync(
        PdfConversionRequest request, Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        // Printing has finished and its render slot is free before the first byte goes out, so a slow
        // reader holds neither, and a failed render writes nothing.
        await using var pdf = await PrintToFileAsync(request, cancellationToken);
        // Below the large object heap threshold; the default buffer is not.
        await pdf.CopyToAsync(destination, bufferSize: 64 * 1024, cancellationToken);
    }

    /// <summary>Prints into a temporary file that is deleted when the returned stream is closed.</summary>
    private async Task<FileStream> PrintToFileAsync(PdfConversionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var print = PrintParameters.From(request.Options, _options.DefaultPdfFormat);
        var limit = TimeLimit(request.Options);
        if (limit <= TimeSpan.Zero) throw new ArgumentException("The PDF timeout must be positive.", nameof(request));

        await _slots.WaitAsync(cancellationToken);
        FileStream? file = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(limit);
            try
            {
                file = CreateTemporaryFile();
                await PrintWithRetryAsync(request, print, file, timeout.Token);
                file.Position = 0;
                var result = file;
                file = null; // now the caller's to close
                return result;
            }
            catch (Exception ex) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException("PDF rendering was cancelled.", ex, cancellationToken);
            }
            catch (Exception ex) when (timeout.IsCancellationRequested || ex is System.TimeoutException)
            {
                throw new ReportPdfException(
                    $"'{request.ReportPath}' did not finish within {limit.TotalSeconds:0.#}s.", ex);
            }
            catch (PlaywrightException ex)
            {
                throw new ReportPdfException($"Chromium could not print '{request.ReportPath}': {ex.Message}", ex);
            }
        }
        finally
        {
            if (file is not null) await file.DisposeAsync();
            _slots.Release();
        }
    }

    private TimeSpan TimeLimit(PdfRenderOptions options) => options.Timeout ?? _options.PdfTimeout;

    private static FileStream CreateTemporaryFile()
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose,
        };
        // Reports may hold private data: only this user may read the file.
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(Path.Combine(Path.GetTempPath(), $"reportforge-{Guid.NewGuid():N}.pdf"), options);
    }

    private async Task PrintWithRetryAsync(
        PdfConversionRequest request, PrintParameters print, Stream output, CancellationToken cancellationToken)
    {
        var browser = await browsers.GetAsync(cancellationToken);
        try
        {
            await PrintAsync(browser, request, print, output, cancellationToken);
        }
        catch (PlaywrightException ex) when (!browser.IsConnected && !cancellationToken.IsCancellationRequested)
        {
            // The browser died under us. Try once more on a fresh one.
            logger.LogWarning(ex, "Chromium stopped while printing {Report}; retrying.", request.ReportPath);
            output.SetLength(0);
            await PrintAsync(await browsers.GetAsync(cancellationToken), request, print, output, cancellationToken);
        }
    }

    private async Task PrintAsync(IBrowser browser, PdfConversionRequest request, PrintParameters print, Stream output,
        CancellationToken cancellationToken)
    {
        // A context per document: no shared cache, cookies or storage between reports.
        var context = await browser.NewContextAsync(new()
        {
            JavaScriptEnabled = request.Options.EnableJavaScript,
            ServiceWorkers = ServiceWorkerPolicy.Block,
        });
        try
        {
            // Playwright calls take no token; stop waiting on cancel and let closing the context end the work.
            var work = LoadAndPrintAsync(context, request, print, output);
            _ = work.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            await work.WaitAsync(cancellationToken);
        }
        finally
        {
            try { await context.CloseAsync(); }
            catch (PlaywrightException) { /* browser already gone */ }
        }
    }

    private async Task LoadAndPrintAsync(
        IBrowserContext context, PdfConversionRequest request, PrintParameters print, Stream output)
    {
        var documentUrl = DocumentUrl(request.ReportPath);
        await context.RouteAsync("**/*", route => HandleAsync(route, documentUrl, request));
        await context.RouteWebSocketAsync("**/*", socket => _ = socket.CloseAsync());

        var page = await context.NewPageAsync();
        var milliseconds = (float)TimeLimit(request.Options).TotalMilliseconds;
        page.SetDefaultTimeout(milliseconds);
        await page.GotoAsync(documentUrl.AbsoluteUri, new() { WaitUntil = WaitUntilState.Load });
        if (request.Options.WaitForSelector is { } selector) await page.WaitForSelectorAsync(selector);
        await page.EvaluateAsync("() => document.fonts.ready.then(() => null)");

        await print.WriteAsync(await context.NewCDPSessionAsync(page), output);
    }

    private static Uri DocumentUrl(string reportPath)
    {
        var folders = reportPath.Split('/')[..^1].Select(Uri.EscapeDataString);
        return new Uri($"https://{Host}/{string.Join('/', folders.Append(DocumentName))}");
    }

    private async Task HandleAsync(IRoute route, Uri documentUrl, PdfConversionRequest request)
    {
        try
        {
            var url = new Uri(route.Request.Url);
            if (url.AbsoluteUri == documentUrl.AbsoluteUri)
            {
                await route.FulfillAsync(new() { Body = request.Html, ContentType = "text/html; charset=utf-8" });
            }
            else if (url.Host == Host)
            {
                if (assets.Find(Uri.UnescapeDataString(url.AbsolutePath.TrimStart('/')), request.Options.Tenant) is { } asset)
                {
                    await route.FulfillAsync(new() { Path = asset.FullPath, ContentType = asset.ContentType });
                }
                else
                {
                    logger.LogWarning("{Report}: asset {Path} not found or not allowed.", request.ReportPath, url.AbsolutePath);
                    await route.FulfillAsync(new() { Status = 404 });
                }
            }
            else
            {
                await ForwardAsync(route, url, request.ReportPath);
            }
        }
        catch (PlaywrightException ex)
        {
            // An unreachable host, or the page closing while a request is still being answered.
            logger.LogWarning("{Report}: request failed: {Reason}", request.ReportPath, ex.Message);
            try { await route.AbortAsync(); } // never leave the page waiting for an answer
            catch (PlaywrightException) { /* page already gone */ }
        }
    }

    /// <summary>
    /// Fetches an allowed resource here and hands it to the page. Letting Chromium request it would fail for
    /// loopback and local network hosts, and would follow redirects to hosts that are not allowed.
    /// </summary>
    private async Task ForwardAsync(IRoute route, Uri url, string report)
    {
        for (var redirects = 0; redirects <= MaxRedirects; redirects++)
        {
            if (url.Scheme is not ("http" or "https") || !_options.AllowedHosts.Contains(url.Host)) break;

            var response = await route.FetchAsync(new() { Url = url.AbsoluteUri, MaxRedirects = 0 });
            if (response.Status is not (301 or 302 or 303 or 307 or 308) ||
                !response.Headers.TryGetValue("location", out var location))
            {
                await route.FulfillAsync(new() { Response = response });
                return;
            }
            url = new Uri(url, location);
        }

        logger.LogWarning("{Report}: blocked request to {Url}. Add the host to AllowedHosts if intended.",
            report, url.GetLeftPart(UriPartial.Path));
        await route.AbortAsync();
    }

    public void Dispose() => _slots.Dispose();
}
