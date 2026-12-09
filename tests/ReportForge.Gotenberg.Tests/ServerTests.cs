using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AspNet.Core.ReportForge.Gotenberg.Tests;

/// <summary>Against a real Gotenberg, mostly beside the in-process Chromium.</summary>
public sealed class ServerTests
{
    private static readonly string[] Reports =
        ["Invoice/Invoice.cshtml", "Ticket/EventTicket.cshtml", "Receipt/Receipt.cshtml", "Monthly/Summary.razor", "Sales/RegionSales.cshtml"];

    [GotenbergFact]
    public async Task The_demo_reports_come_out_alike_on_both_converters()
    {
        await using var gotenberg = await ReportHost.StartAsync(GotenbergFactAttribute.Server);
        await using var chromium = await ReportHost.StartAsync(null);

        foreach (var report in Reports)
        {
            var json = await File.ReadAllTextAsync(Path.Combine(gotenberg.Root, Path.ChangeExtension(report, ".sample.json")));
            var remote = await gotenberg.Engine.RenderPdfFromJsonAsync(report, json);
            var local = await chromium.Engine.RenderPdfFromJsonAsync(report, json);

            var pages = (Remote: Pdf.Pages(remote), Local: Pdf.Pages(local));
            Assert.True(pages.Remote.Count == pages.Local.Count, $"{report}: {pages.Remote.Count} pages, not {pages.Local.Count}");
            foreach (var (a, b) in pages.Remote.Zip(pages.Local))
                Assert.True(Math.Abs(a.Width - b.Width) <= 2 && Math.Abs(a.Height - b.Height) <= 2, $"{report}: {a} is not {b}");
            // The same letters, whatever order each version writes them in.
            Assert.True(Sorted(remote) == Sorted(local), $"{report}: text differs.\n{Pdf.Text(remote)}\n{Pdf.Text(local)}");
        }

        static string Sorted(byte[] pdf) => new(Pdf.Text(pdf).Where(char.IsAsciiLetterOrDigit).Order().ToArray());
    }

    [GotenbergFact]
    public async Task Styles_images_and_fonts_are_applied()
    {
        await using var host = await ReportHost.StartAsync(GotenbergFactAttribute.Server);
        host.Write("A/A.cshtml", """
            <!DOCTYPE html><html><head><link rel="stylesheet" href="A.css"></head>
            <body><p class="bn">বাংলা</p><p id="styled">x</p><img src="/_Assets/company-logo.svg"></body></html>
            """);
        host.Write("A/A.css", """
            @page { size: 100mm 60mm; }
            @font-face { font-family: bundled; src: url('/_Fonts/NotoSansBengali-Regular.woff2'); }
            .bn { font-family: bundled; }
            #styled::after { content: 'STYLED'; }
            """);

        var pdf = await host.Engine.RenderPdfAsync("A/A.cshtml");

        Assert.Contains("STYLED", Pdf.Text(pdf));
        Assert.Equal((283, 170), Assert.Single(Pdf.Pages(pdf)));
        Assert.Contains("NotoSansBengali", Pdf.Raw(pdf));
    }

    [GotenbergFact]
    public async Task Tenants_watermarks_streams_and_merging_work()
    {
        await using var host = await ReportHost.StartAsync(GotenbergFactAttribute.Server);
        host.Write("T.cshtml", "<p>shared</p>");
        host.Write("_Tenants/acme/T.cshtml", "<p>acme</p>");
        var options = new PdfRenderOptions { Tenant = "acme", Watermark = "DRAFT" };

        var stream = new MemoryStream();
        await host.Engine.RenderPdfToStreamAsync("T.cshtml", stream, options: options);
        var merged = await host.Engine.RenderMergedPdfAsync([new("T.cshtml"), new("T.cshtml", Options: options)]);

        Assert.Contains("acme", Pdf.Text(stream.ToArray()));
        Assert.Contains("DRAFT", Pdf.Text(stream.ToArray()));
        Assert.Equal(2, Pdf.Pages(merged).Count);
        Assert.Contains("shared", Pdf.Text(merged));
    }

    [GotenbergFact]
    public async Task Header_and_footer_are_printed_with_page_numbers()
    {
        await using var host = await ReportHost.StartAsync(GotenbergFactAttribute.Server);
        host.Write("H.cshtml", "<p>one</p><p style=\"break-before:page\">two</p>");

        var pdf = await host.Engine.RenderPdfAsync("H.cshtml", options: new PdfRenderOptions
        {
            Margins = PdfMargins.All("20mm"),
            HeaderHtml = "<div style=\"font-size:12px;width:100%;text-align:center\">TOPLINE</div>",
            FooterHtml = $"<div style=\"font-size:12px;width:100%;text-align:center\">page {PdfPageFields.PageNumber} of {PdfPageFields.TotalPages}</div>",
        });

        Assert.Equal(2, Pdf.Pages(pdf).Count);
        Assert.Contains("TOPLINE", Pdf.Text(pdf));
        Assert.Contains("page2of2", Pdf.Text(pdf));
    }

    [GotenbergFact]
    public async Task Scripts_run_only_when_asked_for()
    {
        await using var host = await ReportHost.StartAsync(GotenbergFactAttribute.Server, scripts: true);
        host.Write("J.cshtml", """
            <html><head><script src="j.js"></script></head>
            <body><p id="a">static</p><p id="b">static</p><img src="x" onerror="document.getElementById('a').textContent='HANDLER'">
            <script>document.getElementById('b').textContent = 'INLINE';</script></body></html>
            """);
        host.Write("j.js", "document.addEventListener('DOMContentLoaded', () => document.body.append('FROMFILE'));");

        var off = Pdf.Text(await host.Engine.RenderPdfAsync("J.cshtml"));
        var on = Pdf.Text(await host.Engine.RenderPdfAsync("J.cshtml", options: new PdfRenderOptions { EnableJavaScript = true }));

        Assert.Equal("staticstatic", off);
        Assert.Contains("HANDLER", on);
        Assert.Contains("INLINE", on);
        Assert.Contains("FROMFILE", on);
    }

    /// <summary>A server on this machine that the Gotenberg container can reach, recording what is asked of it.</summary>
    private sealed class Recorder : IDisposable
    {
        private readonly TcpListener _listener =
            new(OperatingSystem.IsLinux() ? IPAddress.Any : IPAddress.Loopback, 0);

        public ConcurrentQueue<string> Paths { get; } = new();
        public int Port { get; }

        public Recorder()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    var stream = client.GetStream();
                    var buffer = new byte[4096];
                    var read = await stream.ReadAsync(buffer);
                    var line = Encoding.ASCII.GetString(buffer, 0, read).Split(' ');
                    if (line.Length > 1) Paths.Enqueue(line[1]);
                    await stream.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
                }
            });
        }

        public void Dispose() => _listener.Stop();
    }

    [GotenbergFact]
    public async Task Other_sites_are_reached_only_when_allowed()
    {
        using var site = new Recorder();
        var url = $"http://host.docker.internal:{site.Port}";
        var report = $$"""
            <html><head><link rel="stylesheet" href="{{url}}/style.css"><style>p { background: url({{url}}/background.png) }</style></head>
            <body><p>x</p><img src="{{url}}/image.png"><iframe src="{{url}}/frame"></iframe></body></html>
            """;

        await using (var blocked = await ReportHost.StartAsync(GotenbergFactAttribute.Server, scripts: true))
        {
            blocked.Write("N.cshtml", report);
            await blocked.Engine.RenderPdfAsync("N.cshtml");
            await blocked.Engine.RenderPdfAsync("N.cshtml", options: new PdfRenderOptions { EnableJavaScript = true });
        }
        Assert.Empty(site.Paths);

        // Proof that the server above could have been reached at all.
        await using var allowed = await ReportHost.StartAsync(GotenbergFactAttribute.Server,
            o => o.AllowedHosts.Add("host.docker.internal"));
        allowed.Write("N.cshtml", report);
        await allowed.Engine.RenderPdfAsync("N.cshtml");
        Assert.Contains("/image.png", site.Paths);
        Assert.Contains("/style.css", site.Paths);
    }

    // Proves only that the server's files do not end up in a PDF: Gotenberg may refuse such a document (which is
    // good too) or print it without the frame. Which of the two happens is not this library's to guarantee.
    [GotenbergFact]
    public async Task Files_of_the_server_never_end_up_in_the_pdf()
    {
        await using var host = await ReportHost.StartAsync(GotenbergFactAttribute.Server, scripts: true);
        host.Write("P.cshtml", "<iframe src=\"file:///etc/passwd\" style=\"width:600px;height:400px\"></iframe><p>after</p>");

        foreach (var scripts in new[] { false, true })
        {
            string text;
            try
            {
                text = Pdf.Text(await host.Engine.RenderPdfAsync("P.cshtml", options: new PdfRenderOptions { EnableJavaScript = scripts }));
            }
            catch (ReportPdfException)
            {
                continue; // refused outright is fine too
            }
            Assert.DoesNotContain("root:", text);
        }
    }

    [GotenbergFact]
    public async Task Archival_formats_are_produced_with_fonts_embedded()
    {
        await using var host = await ReportHost.StartAsync(GotenbergFactAttribute.Server);
        host.Write("A.cshtml", """
            <html><head><style>@@font-face { font-family: b; src: url('/_Fonts/NotoSansBengali-Regular.woff2') }
            .bn { font-family: b }</style></head><body><p>Archive</p><p class="bn">বাংলা</p></body></html>
            """);

        foreach (var (format, part) in new[] { ("PDF/A-2b", "2"), ("PDF/A-3b", "3") })
        {
            var pdf = await host.Engine.RenderPdfAsync("A.cshtml", options: new PdfRenderOptions { PdfA = format });

            Assert.Matches($"pdfaid:part(>|=\"){part}", Pdf.Raw(pdf));
            Assert.Contains("NotoSansBengali", Pdf.Raw(pdf));
            Assert.Contains("Archive", Pdf.Text(pdf));
        }
    }
}
