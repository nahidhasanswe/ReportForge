using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using AspNet.Core.ReportForge.IntegrationTests.Components;

namespace AspNet.Core.ReportForge.IntegrationTests;

public sealed class ComponentPdfTests : IAsyncLifetime
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("reportforge-component-pdf-");
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _url = "";

    private string Root => Path.Combine(_temp.FullName, "Reports");
    private IReportEngine Engine => _app.Services.GetRequiredService<IReportEngine>();

    public async Task InitializeAsync()
    {
        // The component's folder exists only for its stylesheet; "New/" does not exist at all.
        Directory.CreateDirectory(Path.Combine(Root, "Cards"));
        File.WriteAllText(Path.Combine(Root, "Cards", "Card.css"), "#x::after { content: ' STYLED' }");
        File.WriteAllText(Path.Combine(Root, "Zed.cshtml"), "<p>zed</p>");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ComponentPdfTests).Assembly.GetName().Name,
            ContentRootPath = _temp.FullName,
            EnvironmentName = "Development",
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddReportForge(o => o.StudioAllowEditing = true)
            .AddPlaywrightPdfConverter()
            .AddRazorReport<Card>("Cards/Card.razor")
            .AddRazorReport<Card>("New/Card.razor");
        _app = builder.Build();
        _app.MapReportForgeStudio();
        await _app.StartAsync();
        _url = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _client = new HttpClient { BaseAddress = new Uri($"{_url}/report-studio/") };
        _client.DefaultRequestHeaders.Add("X-ReportForge", "1");
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        _temp.Delete(recursive: true);
    }

    [Fact]
    public async Task A_component_prints_with_the_stylesheet_from_its_report_folder()
    {
        var pdf = await Engine.RenderPdfFromJsonAsync("Cards/Card.razor", """{ "name": "World" }""");

        Assert.Equal("helloWorldSTYLED", Pdf.Read(pdf)[0].Text);
    }

    [Fact]
    public async Task Components_and_templates_can_be_merged()
    {
        var pdf = await Engine.RenderMergedPdfAsync([new("Cards/Card.razor", new Card.Data("A")), new("Zed.cshtml")]);

        Assert.Equal(["helloASTYLED", "zed"], Pdf.Read(pdf).Select(p => p.Text));
    }

    [Fact]
    public async Task The_studio_saves_a_sample_for_a_component_and_renders_it()
    {
        var saved = await _client.PostAsJsonAsync("api/save-sample", new { report = "New/Card.razor", json = """{ "name": "Saved" }""" });
        saved.EnsureSuccessStatusCode();
        Assert.True(File.Exists(Path.Combine(Root, "New", "Card.sample.json")));

        var sample = await _client.GetFromJsonAsync<JsonElement>("api/sample?report=New%2FCard.razor");
        var html = await (await _client.PostAsJsonAsync("api/render",
            new { report = "New/Card.razor", json = sample.GetProperty("json").GetString(), format = "html" }))
            .Content.ReadAsStringAsync();

        Assert.Contains("hello Saved", html);
        Assert.Contains("<base href=\"/report-studio/assets/New/\">", html);
    }

    [Fact]
    public async Task The_editing_studio_previews_components_without_opening_a_file_for_them()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync();
        var page = await browser.NewPageAsync();
        var errors = new List<string>();
        page.PageError += (_, error) => errors.Add(error);

        await page.GotoAsync($"{_url}/report-studio#Cards%2FCard.razor");
        var preview = page.FrameLocator("#sheet").Locator("#x");
        await Assertions.Expect(preview).ToContainTextAsync("hello");

        await page.Locator("#tree button[data-path='Zed.cshtml']").ClickAsync();
        await Assertions.Expect(page.FrameLocator("#sheet").Locator("p")).ToHaveTextAsync("zed");
        await page.Locator("#tree button[data-path='New/Card.razor']").ClickAsync();
        await Assertions.Expect(preview).ToContainTextAsync("hello");

        await Assertions.Expect(page.Locator("#tree button[data-path='New/Card.razor']")).ToContainTextAsync("previewing");
        await Assertions.Expect(page.Locator("#error")).ToBeHiddenAsync();
        Assert.Empty(errors);
    }
}
