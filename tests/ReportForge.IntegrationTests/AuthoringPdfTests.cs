using System.Net;
using System.Net.Http.Json;

namespace AspNet.Core.ReportForge.IntegrationTests;

public sealed class AuthoringPdfTests : IAsyncLifetime
{
    private readonly PdfHost _host = new();

    public Task InitializeAsync()
    {
        _host.Write("Pages.cshtml", "<p>one</p><p style=\"break-before: page\">two</p><p style=\"break-before: page\">three</p>");
        _host.Write("Doc/Doc.cshtml", "<link rel=\"stylesheet\" href=\"look.css\"><p id=\"x\">body</p>");
        _host.Write("Doc/look.css", "#x::after { content: 'SHARED' }");
        _host.Write("_Tenants/acme/Doc/look.css", "#x::after { content: 'ACME' }");
        _host.Write("Peek.cshtml", "<link rel=\"stylesheet\" href=\"/_Tenants/acme/Doc/look.css\"><p id=\"x\">body</p>");
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_watermark_is_printed_on_every_page()
    {
        // Several renders: an earlier design passed some attempts and failed others.
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var pages = Pdf.Read(await _host.Engine.RenderPdfAsync("Pages.cshtml", options: new() { Watermark = "VOID" }));

            Assert.Equal(3, pages.Count);
            Assert.All(pages, page => Assert.Contains("VOID", page.Text));
        }
    }

    [Fact]
    public async Task The_pdf_loads_a_tenants_own_stylesheet_and_nobody_elses()
    {
        async Task<string> Text(string report, string? tenant) =>
            Pdf.Read(await _host.Engine.RenderPdfAsync(report, options: new() { Tenant = tenant }))[0].Text;

        Assert.Equal("bodySHARED", await Text("Doc/Doc.cshtml", null));
        Assert.Equal("bodyACME", await Text("Doc/Doc.cshtml", "acme"));
        Assert.Equal("bodySHARED", await Text("Doc/Doc.cshtml", "beta"));
        Assert.Equal("body", await Text("Peek.cshtml", "beta"));
    }

    [Fact]
    public async Task The_studio_lists_tenants_and_previews_with_one()
    {
        await using var studio = await StudioHost.StartAsync();
        studio.Write("Doc/Doc.cshtml", "<link rel=\"stylesheet\" href=\"look.css\"><p>shared</p>");
        studio.Write("Doc/look.css", "p { color: black }");
        studio.Write("_Tenants/acme/Doc/Doc.cshtml", "<link rel=\"stylesheet\" href=\"look.css\"><p>acme</p>");
        studio.Write("_Tenants/acme/Doc/look.css", "p { color: red }");
        Directory.CreateDirectory(Path.Combine(studio.Root, "_Tenants", "not a key"));

        var tenants = await studio.Client.GetFromJsonAsync<string[]>("api/tenants");
        var html = await (await studio.PostAsync("api/render",
            new { report = "Doc/Doc.cshtml", format = "html", tenant = "acme" })).Content.ReadAsStringAsync();

        Assert.Equal(["acme"], tenants!);
        Assert.Contains("<p>acme</p>", html);
        Assert.Contains("<base href=\"/report-studio/tenant-assets/acme/Doc/\">", html);
        Assert.Equal("p { color: red }", await studio.Client.GetStringAsync("tenant-assets/acme/Doc/look.css"));
        Assert.Equal("p { color: black }", await studio.Client.GetStringAsync("assets/Doc/look.css"));
        var direct = await studio.Client.GetAsync("assets/_Tenants/acme/Doc/look.css");
        Assert.Equal(HttpStatusCode.NotFound, direct.StatusCode);
    }
}
