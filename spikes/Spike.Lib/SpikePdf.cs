using Microsoft.Playwright;

namespace Spike.Lib;

public sealed record PdfResult(byte[] Pdf, string Probe, List<string> Log);

public static class SpikePdf
{
    private const string Origin = "https://reportforge.local";

    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".css"] = "text/css", [".png"] = "image/png", [".svg"] = "image/svg+xml", [".ttf"] = "font/ttf"
    };

    // Reports what actually loaded, so success does not rest on eyeballing the PDF.
    private const string Probe = """
        async () => {
          await document.fonts.ready;
          return JSON.stringify({
            images: [...document.images].map(i => i.naturalWidth),
            fonts: [...document.fonts].map(f => f.family + ':' + f.status),
            h1Color: getComputedStyle(document.querySelector('h1')).color
          });
        }
        """;

    /// <summary>Proposed approach: serve HTML and assets from a virtual origin via request routing.</summary>
    public static async Task<PdfResult> RoutedAsync(IBrowser browser, string root, string folder, string html)
    {
        var log = new List<string>();
        var documentUrl = $"{Origin}/{folder}/__report__.html";
        await using var context = await browser.NewContextAsync(new() { JavaScriptEnabled = false });
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/*", async route =>
        {
            var url = new Uri(route.Request.Url);
            if (route.Request.Url == documentUrl)
            {
                await route.FulfillAsync(new() { Body = html, ContentType = "text/html; charset=utf-8" });
                return;
            }
            var file = url.Host == "reportforge.local"
                ? ReportPathResolver.Resolve(root, Uri.UnescapeDataString(url.AbsolutePath.TrimStart('/')))
                : null;
            if (file is not null && File.Exists(file) && Types.TryGetValue(Path.GetExtension(file), out var type))
            {
                log.Add("served " + url.AbsolutePath);
                await route.FulfillAsync(new() { Path = file, ContentType = type });
            }
            else
            {
                log.Add("blocked " + route.Request.Url);
                await route.AbortAsync();
            }
        });
        await page.GotoAsync(documentUrl, new() { WaitUntil = WaitUntilState.Load });
        return await FinishAsync(page, log);
    }

    /// <summary>Original plan: SetContent with a file:// base href. Kept only for comparison.</summary>
    public static async Task<PdfResult> FileBaseAsync(IBrowser browser, string root, string folder, string html)
    {
        var baseTag = $"<base href=\"{new Uri(Path.Combine(root, folder) + "/").AbsoluteUri}\">";
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(html.Replace("<head>", "<head>" + baseTag), new() { WaitUntil = WaitUntilState.Load });
        var result = await FinishAsync(page, []);
        await page.CloseAsync();
        return result;
    }

    private static async Task<PdfResult> FinishAsync(IPage page, List<string> log)
    {
        var probe = await page.EvaluateAsync<string>(Probe);
        var pdf = await page.PdfAsync(new() { PrintBackground = true, PreferCSSPageSize = true });
        return new PdfResult(pdf, probe, log);
    }
}
