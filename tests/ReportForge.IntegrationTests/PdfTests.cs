using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ReportForge.IntegrationTests;

public sealed class PdfTests : IAsyncLifetime
{
    // A 1x1 PNG.
    private const string Png =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    private readonly PdfHost _host = new();
    private IReportEngine Engine => _host.Engine;

    public Task InitializeAsync()
    {
        _host.Write("Plain.cshtml", "<!DOCTYPE html><html><head></head><body><p>Hello @Model.name</p></body></html>");
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private Task<byte[]> Plain(PdfRenderOptions? options = null) =>
        Engine.RenderPdfAsync("Plain.cshtml", new { name = "World" }, options);

    private async Task<PdfPageInfo> Render(string report, PdfRenderOptions? options = null) =>
        Pdf.Read(await Engine.RenderPdfAsync(report, options: options))[0];

    [Fact]
    public async Task Default_format_is_A4_and_calls_can_override_it()
    {
        var a4 = Pdf.Read(await Plain())[0];
        var letter = Pdf.Read(await Plain(new() { PageFormat = "Letter" }))[0];
        var landscape = Pdf.Read(await Plain(new() { Landscape = true }))[0];

        Assert.Equal((595, 842), (a4.Width, a4.Height), SizeComparer.Instance);
        Assert.Equal((612, 792), (letter.Width, letter.Height), SizeComparer.Instance);
        Assert.Equal((842, 595), (landscape.Width, landscape.Height), SizeComparer.Instance);
        Assert.Contains("HelloWorld", a4.Text);
    }

    [Fact]
    public async Task Css_page_size_wins_over_the_format()
    {
        _host.Write("Receipt.cshtml", "<style>@@page { size: 80mm 200mm; margin: 4mm }</style><p>receipt</p>");

        var page = await Render("Receipt.cshtml", new() { PageFormat = "A4" });

        Assert.Equal((227, 567), (page.Width, page.Height), SizeComparer.Instance);
    }

    [Fact]
    public async Task Relative_and_root_relative_assets_load()
    {
        _host.Write("_Assets/base.css", "#shared::after { content: 'SHARED-CSS' }");
        _host.Write("My Reports #1/local.css", "#local::after { content: 'LOCAL-CSS' }");
        File.WriteAllBytes(Path.Combine(_host.Root, "_Assets", "dot.png"), Convert.FromBase64String(Png));
        _host.Write("My Reports #1/Assets.cshtml", """
            <head><link rel="stylesheet" href="/_Assets/base.css"><link rel="stylesheet" href="local.css"></head>
            <body><p id="shared"></p><p id="local"></p><img src="/_Assets/dot.png" width="40" height="40"></body>
            """);

        var page = await Render("My Reports #1/Assets.cshtml");

        Assert.Contains("SHARED-CSS", page.Text);
        Assert.Contains("LOCAL-CSS", page.Text);
        Assert.Equal(1, page.Images);
        Assert.Empty(_host.Logs);
    }

    [Fact]
    public async Task Local_web_fonts_load()
    {
        // Uses whatever TrueType font the machine has; nothing to check on a machine without one.
        var font = new[] { "/System/Library/Fonts/Supplemental/Comic Sans MS.ttf",
                           "/usr/share/fonts/truetype/dejavu/DejaVuSerif.ttf",
                           @"C:\Windows\Fonts\comic.ttf" }.FirstOrDefault(File.Exists);
        if (font is null) return;
        Directory.CreateDirectory(Path.Combine(_host.Root, "_Assets"));
        File.Copy(font, Path.Combine(_host.Root, "_Assets", "face.ttf"));
        _host.Write("Font.cshtml",
            "<style>@@font-face { font-family: Custom; src: url('/_Assets/face.ttf') } body { font-family: Custom }</style><p>text</p>");

        var page = await Render("Font.cshtml");

        var expected = Path.GetFileNameWithoutExtension(font).Replace(" ", "");
        expected = expected == "comic" ? "ComicSans" : expected;
        Assert.Contains(page.Fonts, f => f.Replace("-", "").Contains(expected, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Templates_data_files_and_files_outside_the_folder_are_not_served()
    {
        _host.Write("Secret.sample.json", "{}");
        _host.Write("../outside.css", "#x::after { content: 'LEAKED' }");
        _host.Write("Snoop.cshtml", """
            <link rel="stylesheet" href="..%2foutside.css">
            <img src="Secret.sample.json"><img src="Plain.cshtml"><img src="file:///etc/hosts"><p id="x">ok</p>
            """);

        var page = await Render("Snoop.cshtml");

        Assert.DoesNotContain("LEAKED", page.Text);
        Assert.Contains(_host.Logs, m => m.Contains("Secret.sample.json"));
        Assert.Contains(_host.Logs, m => m.Contains("Plain.cshtml"));
        Assert.Contains(_host.Logs, m => m.Contains("outside.css"));
    }

    [Fact]
    public async Task Other_hosts_are_blocked_unless_allowed()
    {
        await using var server = await StartCssServerAsync();
        var url = AddressOf(server);
        const string template = "<link rel=\"stylesheet\" href=\"URL/x.css\"><p id=\"x\">text</p>";

        _host.Write("Remote.cshtml", template.Replace("URL", url));
        var blocked = await Render("Remote.cshtml");

        await using var open = new PdfHost(o => o.AllowedHosts.Add("127.0.0.1"));
        open.Write("Remote.cshtml", template.Replace("URL", url));
        var allowed = Pdf.Read(await open.Engine.RenderPdfAsync("Remote.cshtml"))[0];

        Assert.DoesNotContain("REMOTE-CSS", blocked.Text);
        Assert.Contains(_host.Logs, m => m.Contains("blocked request"));
        Assert.Contains("REMOTE-CSS", allowed.Text);
    }

    [Theory]
    [InlineData("moved.css", true)]
    [InlineData("away.css", false)]
    public async Task Redirects_are_followed_only_to_allowed_hosts(string path, bool loads)
    {
        await using var server = await StartCssServerAsync();
        await using var host = new PdfHost(o => o.AllowedHosts.Add("127.0.0.1"));
        host.Write("Remote.cshtml", $"<link rel=\"stylesheet\" href=\"{AddressOf(server)}/{path}\"><p id=\"x\">text</p>");

        var page = Pdf.Read(await host.Engine.RenderPdfAsync("Remote.cshtml"))[0];

        Assert.Equal(loads, page.Text.Contains("REMOTE-CSS"));
        Assert.Equal(!loads, host.Logs.Any(m => m.Contains("blocked request to http://localhost")));
    }

    [Fact]
    public async Task An_unreachable_allowed_host_does_not_hang_the_render()
    {
        await using var host = new PdfHost(o => o.AllowedHosts.Add("127.0.0.1"));
        host.Write("Down.cshtml", "<link rel=\"stylesheet\" href=\"http://127.0.0.1:1/x.css\"><p>text</p>");

        var page = Pdf.Read(await host.Engine.RenderPdfAsync("Down.cshtml"))[0];

        Assert.Contains("text", page.Text);
        Assert.Contains(host.Logs, m => m.Contains("request failed"));
    }

    private static string AddressOf(WebApplication server) =>
        server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

    private static async Task<WebApplication> StartCssServerAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.MapGet("/x.css", () => Results.Text("#x::after { content: 'REMOTE-CSS' }", "text/css"));
        app.MapGet("/moved.css", () => Results.Redirect("/x.css"));
        // "localhost" is the same server under a name that is not on the allow list.
        app.MapGet("/away.css", (HttpRequest request) => Results.Redirect($"http://localhost:{request.Host.Port}/x.css"));
        await app.StartAsync();
        return app;
    }

    [Fact]
    public async Task Table_headers_repeat_and_css_margin_boxes_number_pages()
    {
        _host.Write("Long.cshtml", """
            <!DOCTYPE html><html><head>
            <style>@@page { size: A4; margin: 20mm; @@bottom-center { content: "Page " counter(page) " of " counter(pages); } }</style>
            </head><body><table><thead><tr><th>COLUMNHEADING</th></tr></thead><tbody>
            @for (var i = 0; i < 120; i++) { <tr><td>row @i</td></tr> }
            </tbody></table></body></html>
            """);

        var pages = Pdf.Read(await Engine.RenderPdfAsync("Long.cshtml"));

        Assert.True(pages.Count > 1);
        Assert.All(pages, p => Assert.Contains("COLUMNHEADING", p.Text));
        Assert.Contains($"Page1of{pages.Count}", pages[0].Text);
        Assert.Contains($"Page{pages.Count}of{pages.Count}", pages[^1].Text);
    }

    [Fact]
    public async Task Header_and_footer_options_appear_on_the_page()
    {
        var page = Pdf.Read(await Plain(new()
        {
            Margins = PdfMargins.All("25mm"),
            HeaderHtml = "<div style='font-size:10px;width:100%;text-align:center'>TOPLINE</div>",
            FooterHtml = "<div style='font-size:10px;width:100%;text-align:center'>No.<span class='pageNumber'></span>/<span class='totalPages'></span></div>",
        }))[0];

        Assert.Contains("TOPLINE", page.Text);
        Assert.Contains("No.1/1", page.Text);
    }

    [Fact]
    public async Task Scripts_run_only_when_enabled()
    {
        _host.Write("Script.cshtml", "<div id='out'></div><script>document.getElementById('out').innerHTML = '<b id=done>FROM' + 'SCRIPT</b>'</script>");

        var off = await Render("Script.cshtml");
        var on = await Render("Script.cshtml", new() { EnableJavaScript = true, WaitForSelector = "#done" });

        Assert.DoesNotContain("FROMSCRIPT", off.Text);
        Assert.Contains("FROMSCRIPT", on.Text);
    }

    [Fact]
    public async Task Cancellation_stops_a_pdf_in_progress()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Engine.RenderPdfAsync(
            "Plain.cshtml", new { name = "x" }, new() { WaitForSelector = "#never" }, cancel.Token));
    }

    [Fact]
    public async Task A_stuck_report_times_out_and_frees_its_slot()
    {
        await using var host = new PdfHost(o => { o.PdfTimeout = TimeSpan.FromSeconds(5); o.MaxConcurrentPdfRenders = 1; });
        host.Write("Loop.cshtml", "<script>while (true) {}</script>");
        host.Write("Ok.cshtml", "<p>okay</p>");

        var ex = await Assert.ThrowsAsync<ReportPdfException>(
            () => host.Engine.RenderPdfAsync("Loop.cshtml", options: new() { EnableJavaScript = true }));

        Assert.Contains("did not finish", ex.Message);
        Assert.Contains("okay", Pdf.Read(await host.Engine.RenderPdfAsync("Ok.cshtml"))[0].Text);
    }

    [Fact]
    public async Task Twenty_concurrent_pdfs_keep_their_own_content()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(async i =>
            (i, pdf: await Engine.RenderPdfAsync("Plain.cshtml", new { name = $"n{i}n" }))));

        Assert.All(results, r => Assert.Contains($"Hellon{r.i}n", Pdf.Read(r.pdf)[0].Text));
    }

    private sealed class SizeComparer : IEqualityComparer<(int, int)>
    {
        public static readonly SizeComparer Instance = new();
        // Chromium rounds page sizes to its own units.
        public bool Equals((int, int) x, (int, int) y) => Math.Abs(x.Item1 - y.Item1) <= 1 && Math.Abs(x.Item2 - y.Item2) <= 1;
        public int GetHashCode((int, int) size) => 0;
    }
}
