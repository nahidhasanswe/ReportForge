using System.Globalization;
using System.Text.Json;
using Microsoft.Playwright;

namespace ReportForge.Pdf;

/// <summary>
/// Chromium's print command, read back in pieces. Playwright's own <c>PdfAsync</c> sends the same command but
/// collects the whole document into one array. Sizes and units match Playwright's.
/// </summary>
internal sealed record PrintParameters(IReadOnlyDictionary<string, object> Values)
{
    // Small enough that neither the Base64 text nor the bytes reach the large object heap.
    private const int ChunkSize = 30_000;

    private static readonly Dictionary<string, (double Width, double Height)> PaperInches =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Letter"] = (8.5, 11), ["Legal"] = (8.5, 14), ["Tabloid"] = (11, 17), ["Ledger"] = (17, 11),
            ["A0"] = (33.1, 46.8), ["A1"] = (23.4, 33.1), ["A2"] = (16.54, 23.4), ["A3"] = (11.7, 16.54),
            ["A4"] = (8.27, 11.7), ["A5"] = (5.83, 8.27), ["A6"] = (4.13, 5.83),
        };

    public static PrintParameters From(PdfRenderOptions options, string defaultFormat)
    {
        var format = options.PageFormat ?? defaultFormat;
        if (!PaperInches.TryGetValue(format, out var paper))
            throw new ReportPdfException($"Unknown paper format '{format}'. Use one of: {string.Join(", ", PaperInches.Keys)}.");

        var header = options.HeaderHtml;
        var footer = options.FooterHtml;
        var hasHeaderOrFooter = header is not null || footer is not null;
        return new PrintParameters(new Dictionary<string, object>
        {
            ["transferMode"] = "ReturnAsStream",
            ["paperWidth"] = paper.Width,
            ["paperHeight"] = paper.Height,
            ["landscape"] = options.Landscape,
            ["marginTop"] = Inches(options.Margins?.Top),
            ["marginRight"] = Inches(options.Margins?.Right),
            ["marginBottom"] = Inches(options.Margins?.Bottom),
            ["marginLeft"] = Inches(options.Margins?.Left),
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

    /// <summary>A CSS length in px, in, cm or mm (a bare number means px), as inches.</summary>
    internal static double Inches(string? length)
    {
        if (string.IsNullOrWhiteSpace(length)) return 0;
        var text = length.Trim();
        var pixelsPerUnit = text.Length > 2 ? text[^2..].ToLowerInvariant() switch
        {
            "px" => 1, "in" => 96, "cm" => 37.8, "mm" => 3.78, _ => 0,
        } : 0;
        var number = pixelsPerUnit == 0 ? text : text[..^2];
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
            throw new ReportPdfException($"'{length}' is not a length. Use for example 15mm, 1.5cm, 0.5in or 40px.");
        return value * (pixelsPerUnit == 0 ? 1 : pixelsPerUnit) / 96;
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
