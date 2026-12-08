using System.Text.Json;
using Microsoft.Playwright;
using AspNet.Core.ReportForge.Rendering;

namespace AspNet.Core.ReportForge.Pdf;

/// <summary>
/// Chromium's print command, read back in pieces. Playwright's own <c>PdfAsync</c> sends the same command but
/// collects the whole document into one array. Sizes and units match Playwright's.
/// </summary>
internal sealed record PrintParameters(IReadOnlyDictionary<string, object> Values)
{
    // Small enough that neither the Base64 text nor the bytes reach the large object heap.
    private const int ChunkSize = 30_000;

    public static PrintParameters From(PdfRenderOptions options, string defaultFormat)
    {
        var paper = PaperSize.Of(options.PageFormat ?? defaultFormat);

        var header = options.HeaderHtml;
        var footer = options.FooterHtml;
        var hasHeaderOrFooter = header is not null || footer is not null;
        return new PrintParameters(new Dictionary<string, object>
        {
            ["transferMode"] = "ReturnAsStream",
            ["paperWidth"] = paper.Width,
            ["paperHeight"] = paper.Height,
            ["landscape"] = options.Landscape,
            ["marginTop"] = PaperSize.Inches(options.Margins?.Top),
            ["marginRight"] = PaperSize.Inches(options.Margins?.Right),
            ["marginBottom"] = PaperSize.Inches(options.Margins?.Bottom),
            ["marginLeft"] = PaperSize.Inches(options.Margins?.Left),
            ["preferCSSPageSize"] = true,
            ["printBackground"] = true,
            ["displayHeaderFooter"] = hasHeaderOrFooter,
            // An empty element stops Chromium printing its own default header or footer.
            ["headerTemplate"] = hasHeaderOrFooter ? header ?? "<span></span>" : "",
            ["footerTemplate"] = hasHeaderOrFooter ? footer ?? "<span></span>" : "",
            ["generateTaggedPDF"] = false,
            ["generateDocumentOutline"] = false,
        });
    }

    public async Task WriteAsync(ICDPSession session, Stream output)
    {
        var printed = await session.SendAsync("Page.printToPDF", new Dictionary<string, object>(Values));
        var handle = printed!.Value.GetProperty("stream").GetString()!;
        var read = new Dictionary<string, object> { ["handle"] = handle, ["size"] = ChunkSize };

        JsonElement chunk;
        do
        {
            chunk = (await session.SendAsync("IO.read", read))!.Value;
            var data = chunk.GetProperty("data");
            var bytes = chunk.TryGetProperty("base64Encoded", out var encoded) && encoded.GetBoolean()
                ? data.GetBytesFromBase64()
                : System.Text.Encoding.UTF8.GetBytes(data.GetString()!);
            await output.WriteAsync(bytes);
        }
        while (!chunk.GetProperty("eof").GetBoolean());

        await session.SendAsync("IO.close", new Dictionary<string, object> { ["handle"] = handle });
    }
}
