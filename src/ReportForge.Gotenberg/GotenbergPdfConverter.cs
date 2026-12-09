using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AspNet.Core.ReportForge.Assets;
using AspNet.Core.ReportForge.Rendering;

namespace AspNet.Core.ReportForge.Pdf;

/// <summary>
/// Prints through Gotenberg's Chromium route. Gotenberg keeps uploads in one flat folder, so the report's local
/// files are uploaded under new names and the document is changed to refer to those.
/// </summary>
internal sealed class GotenbergPdfConverter(
    HttpClient client,
    AssetInliner assets,
    IOptions<ReportForgeOptions> options,
    IOptions<GotenbergPdfOptions> gotenberg,
    SemaphoreSlim slots,
    ILogger<GotenbergPdfConverter> logger) : IPdfConverter
{
    private const string Route = "forms/chromium/convert/html";
    private const int MaxErrorLength = 300;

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
        // The whole answer is received first, so a failure writes nothing and a slow reader holds no slot.
        await using var pdf = await PrintToFileAsync(request, cancellationToken);
        await pdf.CopyToAsync(destination, bufferSize: 64 * 1024, cancellationToken);
    }

    private async Task<FileStream> PrintToFileAsync(PdfConversionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var limit = request.Options.Timeout ?? options.Value.PdfTimeout;
        if (limit <= TimeSpan.Zero) throw new ArgumentException("The PDF timeout must be positive.", nameof(request));
        if (request.Options.EnableJavaScript && !gotenberg.Value.AllowJavaScript)
        {
            throw new ReportPdfException(
                $"'{request.ReportPath}' asks for JavaScript, which is off for Gotenberg: a script could navigate to " +
                "sites outside AllowedHosts. Restrict the server, then set GotenbergPdfOptions.AllowJavaScript.");
        }

        await slots.WaitAsync(cancellationToken);
        FileStream? file = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(limit);
            try
            {
                using var message = Message(request);
                using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (!response.IsSuccessStatusCode) throw await RefusedAsync(request, response, timeout.Token);

                file = TemporaryPdf.Create();
                await response.Content.CopyToAsync(file, timeout.Token);
                file.Position = 0;
                var result = file;
                file = null; // now the caller's to close
                return result;
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new ReportPdfException($"'{request.ReportPath}' did not finish within {limit.TotalSeconds:0.#}s.", ex);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                throw new ReportPdfException(
                    $"Gotenberg at {client.BaseAddress} could not be used for '{request.ReportPath}': {ex.Message}", ex);
            }
        }
        finally
        {
            if (file is not null) await file.DisposeAsync();
            slots.Release();
        }
    }

    private HttpRequestMessage Message(PdfConversionRequest request)
    {
        var settings = request.Options;
        var paper = PaperSize.Of(settings.PageFormat ?? options.Value.DefaultPdfFormat);

        // Refused rather than stripped: silently printing a different document than the one written would hide the
        // problem, and the refusal names what to change. Nothing has been sent yet.
        foreach (var (part, markup) in new[] { ("document", request.Html), ("header", settings.HeaderHtml), ("footer", settings.FooterHtml) })
        {
            if (markup is not null && DocumentPolicy.ForbiddenRefresh(markup, options.Value.AllowedHosts) is { } target)
            {
                throw new ReportPdfException(
                    $"The {part} of '{request.ReportPath}' has a <meta http-equiv=\"refresh\"> to '{target}', which is not an " +
                    "allowed host. A page that navigates away would print what it finds there, and Gotenberg cannot stop that. " +
                    "Remove the tag, or add the host to AllowedHosts.");
            }
        }

        var uploads = new Dictionary<string, string>(StringComparer.Ordinal); // file on disk -> name in the upload
        var html = assets.Inline(request.Html, request.ReportPath, settings.Tenant, asset =>
        {
            if (!uploads.TryGetValue(asset.FullPath, out var name))
                uploads[asset.FullPath] = name = $"asset{uploads.Count + 1}{Path.GetExtension(asset.FullPath).ToLowerInvariant()}";
            return name;
        });
        foreach (var host in options.Value.AllowedHosts.Where(host => !DocumentPolicy.CanAllow(host)))
        {
            logger.LogWarning("{Report}: Gotenberg cannot allow the host {Host}; only names of letters, digits, '-' and '.', and IPv4 addresses, work. " +
                "What the report loads from it is blocked.", request.ReportPath, host);
        }
        html = DocumentPolicy.Apply(html, settings.EnableJavaScript, options.Value.AllowedHosts);

        var form = new MultipartFormDataContent();
        try
        {
            AddHtml(form, html, "index.html");
            foreach (var (path, name) in uploads) form.Add(new StreamContent(File.OpenRead(path)), "files", name);

            AddLength(form, "paperWidth", paper.Width);
            AddLength(form, "paperHeight", paper.Height);
            AddLength(form, "marginTop", PaperSize.Inches(settings.Margins?.Top));
            AddLength(form, "marginRight", PaperSize.Inches(settings.Margins?.Right));
            AddLength(form, "marginBottom", PaperSize.Inches(settings.Margins?.Bottom));
            AddLength(form, "marginLeft", PaperSize.Inches(settings.Margins?.Left));
            Add(form, "landscape", settings.Landscape ? "true" : "false");
            Add(form, "preferCssPageSize", "true");
            Add(form, "printBackground", "true");
            // Wait until fonts and images have arrived.
            Add(form, "skipNetworkIdleEvent", "false");
            if (settings.WaitForSelector is { } selector) Add(form, "waitForSelector", selector);
            if (settings.PdfA is { } format) Add(form, "pdfa", format);

            // The same policy as the body: a header or footer could otherwise load a host or run a script the body may not.
            if (settings.HeaderHtml is { } header)
                AddHtml(form, DocumentPolicy.Apply(Page(header), settings.EnableJavaScript, options.Value.AllowedHosts), "header.html");
            if (settings.FooterHtml is { } footer)
                AddHtml(form, DocumentPolicy.Apply(Page(footer), settings.EnableJavaScript, options.Value.AllowedHosts), "footer.html");

            var message = new HttpRequestMessage(HttpMethod.Post, Route) { Content = form };
            if (gotenberg.Value.Username is { } user)
                message.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{gotenberg.Value.Password}")));
            return message;
        }
        catch
        {
            form.Dispose();
            throw;
        }
    }

    private static string Page(string body) =>
        $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"></head><body>{body}</body></html>";

    private static void Add(MultipartFormDataContent form, string name, string value) =>
        form.Add(new StringContent(value), name);

    private static void AddLength(MultipartFormDataContent form, string name, double inches) =>
        Add(form, name, inches.ToString("0.#####", CultureInfo.InvariantCulture));

    private static void AddHtml(MultipartFormDataContent form, string html, string fileName)
    {
        var content = new StringContent(html, Encoding.UTF8, "text/html");
        form.Add(content, "files", fileName);
    }

    private static async Task<ReportPdfException> RefusedAsync(
        PdfConversionRequest request, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var detail = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Check the user name and password.",
            HttpStatusCode.ServiceUnavailable => "It ran out of time or is overloaded; see its --api-timeout.",
            _ => "",
        };
        // Only the start is read: the answer is not ours to trust or to keep.
        var buffer = new char[MaxErrorLength];
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken));
        var read = await reader.ReadBlockAsync(buffer, cancellationToken);
        return new ReportPdfException(
            $"Gotenberg refused '{request.ReportPath}' with {(int)response.StatusCode}. {detail} {new string(buffer, 0, read)}".Trim());
    }
}
