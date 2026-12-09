using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;
using AspNet.Core.ReportForge.Rendering;

namespace AspNet.Core.ReportForge.Pdf;

/// <summary>
/// Prints HTML with Chromium. The document and its assets are served from a virtual origin by
/// intercepting requests, so nothing listens on the network and no file:// access is needed.
/// </summary>
internal sealed partial class PlaywrightPdfConverter(
    ChromiumBrowserProvider browsers,
    IReportAssetProvider assets,
    IOptions<ReportForgeOptions> options,
    ILogger<PlaywrightPdfConverter> logger) : IPdfConverter, IDisposable
{
    private const string Host = "reportforge.local";
    private const string DocumentName = "__report__.html";
    private const int MaxRedirects = 5;
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DisconnectGrace = TimeSpan.FromMilliseconds(500);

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
        // Better to fail than to hand back an ordinary PDF to someone who needs an archival one.
        if (request.Options.PdfA is not null)
            throw new ReportPdfException("PDF/A output needs the AspNet.Core.ReportForge.Gotenberg converter.");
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
                file = TemporaryPdf.Create();
                await PrintWithRetryAsync(request, print, file, timeout.Token);
                file.Position = 0;
                var result = file;
                file = null; // now the caller's to close
                return result;
            }
            catch (Exception ex) when (cancellationToken.IsCancellationRequested)
            {
                // Callers with less patience than the PDF timeout must not leave a hung browser in place for good.
                _ = browsers.DiscardIfHungAsync();
                throw new OperationCanceledException("PDF rendering was cancelled.", ex, cancellationToken);
            }
            catch (Exception ex) when (timeout.IsCancellationRequested || ex is System.TimeoutException or TimeoutException)
            {
                // A browser can hang without disconnecting. Left alone it would fail every report from now on.
                await browsers.DiscardIfHungAsync();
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
        // When the browser dies, a call that is waiting on it may never return, or may fail with an unrelated
        // exception. So its disconnecting is watched for beside every call.
        var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Disconnected(object? sender, IBrowser _) => gone.TrySetResult();
        browser.Disconnected += Disconnected;
        IBrowserContext? context = null;
        try
        {
            if (!browser.IsConnected) gone.TrySetResult();

            // A context per document: no shared cache, cookies or storage between reports.
            var opening = browser.NewContextAsync(new()
            {
                JavaScriptEnabled = request.Options.EnableJavaScript,
                ServiceWorkers = ServiceWorkerPolicy.Block,
            });
            try
            {
                await WhileConnectedAsync(opening, browser, gone.Task, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // Nobody will use it, but it must not be left open.
                _ = opening.ContinueWith(t => t.Result.CloseAsync(), TaskContinuationOptions.OnlyOnRanToCompletion);
                throw;
            }
            context = await opening;

            // Playwright calls take no token; stop waiting on cancel and let closing the context end the work.
            await WhileConnectedAsync(
                LoadAndPrintAsync(context, request, print, output), browser, gone.Task, cancellationToken);
        }
        finally
        {
            browser.Disconnected -= Disconnected;
            if (context is not null && browser.IsConnected)
            {
                try { await context.CloseAsync().WaitAsync(CloseTimeout); }
                catch (Exception ex) when (ex is PlaywrightException or System.TimeoutException) { /* browser going away */ }
            }
        }
    }

    /// <summary>Waits for the work, failing with a <see cref="PlaywrightException"/> if the browser is lost.</summary>
    private static async Task WhileConnectedAsync(
        Task work, IBrowser browser, Task gone, CancellationToken cancellationToken)
    {
        _ = work.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        await Task.WhenAny(work, gone).WaitAsync(cancellationToken);
        if (work.IsCompletedSuccessfully) return;

        // A failure can be noticed slightly before the disconnect that caused it.
        if (!gone.IsCompleted) await Task.WhenAny(gone, Task.Delay(DisconnectGrace, cancellationToken));
        if (gone.IsCompleted || !browser.IsConnected)
            throw new PlaywrightException("Chromium stopped while printing.");
        await work; // an ordinary failure of the report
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
                await ForwardAsync(route, url, request);
            }
        }
        catch (Exception ex)
        {
            // An unreachable or slow host, a redirect to nonsense, or the page closing while it is being answered.
            logger.LogWarning("{Report}: request failed: {Reason}", request.ReportPath, ex.Message);
            try { await route.AbortAsync(); } // never leave the page waiting for an answer
            catch (PlaywrightException) { /* page already gone */ }
        }
    }

    /// <summary>
    /// Fetches an allowed resource here and hands it to the page. Letting Chromium request it would fail for
    /// loopback and local network hosts, and would follow redirects to hosts that are not allowed.
    /// </summary>
    private async Task ForwardAsync(IRoute route, Uri url, PdfConversionRequest request)
    {
        // Playwright's own limit of 30 seconds would not follow the report's.
        var milliseconds = (float)TimeLimit(request.Options).TotalMilliseconds;
        for (var redirects = 0; ; redirects++)
        {
            if (url.Scheme is not ("http" or "https") || !_options.AllowedHosts.Contains(url.Host)) break;
            if (redirects > MaxRedirects)
            {
                logger.LogWarning("{Report}: too many redirects (more than {Max}) before {Url}; the request was aborted.",
                    request.ReportPath, MaxRedirects, url.GetLeftPart(UriPartial.Path));
                await route.AbortAsync();
                return;
            }

            var response = await route.FetchAsync(new() { Url = url.AbsoluteUri, MaxRedirects = 0, Timeout = milliseconds });
            if (response.Status is not (301 or 302 or 303 or 307 or 308) ||
                !response.Headers.TryGetValue("location", out var location))
            {
                await FulfillAsync(route, response, url, redirected: redirects > 0);
                return;
            }
            url = new Uri(url, location);
        }

        logger.LogWarning("{Report}: blocked request to {Url}. Add the host to AllowedHosts if intended.",
            request.ReportPath, url.GetLeftPart(UriPartial.Path));
        await route.AbortAsync();
    }

    /// <summary>
    /// The page takes a redirected resource to be where it first asked. A stylesheet's own references are therefore
    /// made complete, from where it was really found.
    /// </summary>
    private static async Task FulfillAsync(IRoute route, IAPIResponse response, Uri url, bool redirected)
    {
        if (redirected && response.Headers.TryGetValue("content-type", out var type)
            && type.StartsWith("text/css", StringComparison.OrdinalIgnoreCase)
            && Completed(await response.BodyAsync(), url, type) is { } css)
        {
            await route.FulfillAsync(new() { Response = response, BodyBytes = css });
            return;
        }
        await route.FulfillAsync(new() { Response = response });
    }

    /// <summary>The stylesheet with complete addresses, in its own encoding, or null if there was nothing to change.</summary>
    private static byte[]? Completed(byte[] body, Uri url, string contentType)
    {
        // Read byte for byte, which keeps any ASCII based encoding as it is; only UTF-16 needs decoding.
        var encoding = body is [0xFF, 0xFE, ..] ? Encoding.Unicode
            : body is [0xFE, 0xFF, ..] ? Encoding.BigEndianUnicode
            : Encoding.Latin1;
        var original = encoding.GetString(body);
        var legacy = contentType.Contains("iso-8859-1", StringComparison.OrdinalIgnoreCase)
            || contentType.Contains("latin1", StringComparison.OrdinalIgnoreCase)
            || contentType.Contains("windows-1252", StringComparison.OrdinalIgnoreCase);
        var changed = CssReference().Replace(original, m =>
        {
            var reference = m.Groups["url"].Value;
            // An address with other letters in it is UTF-8, unless the stylesheet says otherwise.
            if (encoding.Equals(Encoding.Latin1) && !legacy) reference = Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(reference));
            return reference[0] != '#' && Uri.TryCreate(url, reference, out var absolute)
                ? m.Groups["start"].Value + Ascii(absolute.AbsoluteUri)
                : m.Value;
        });
        return changed == original ? null : encoding.GetBytes(changed);
    }

    // Not \s: that takes the bytes 85 and A0, which end many letters in UTF-8, for white space.
    // A host name in other letters would not survive being written one byte to a character.
    private static string Ascii(string address) => string.Concat(Encoding.UTF8.GetBytes(address)
        .Select(b => b < 128 ? ((char)b).ToString() : $"%{b:X2}"));

    [GeneratedRegex(@"(?<start>url\([ \t\r\n\f]*[""']?|@import[ \t\r\n\f]+[""'])(?<url>[^""') \t\r\n\f]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CssReference();

    // The semaphore is not disposed: that would leave renders waiting for a slot waiting for ever.
    public void Dispose() { }
}
