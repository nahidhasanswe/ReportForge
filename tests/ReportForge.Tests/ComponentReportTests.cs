using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using AspNet.Core.ReportForge.Tests.Components;

namespace AspNet.Core.ReportForge.Tests;

public sealed record Stamp(string Text);

public sealed class ComponentReportTests : IAsyncLifetime
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("reportforge-components-");
    private WebApplication _app = null!;

    private IReportEngine Engine => _app.Services.GetRequiredService<IReportEngine>();
    private string Root => Path.Combine(_temp.FullName, "Reports");

    private static readonly Invoice Sample = new("INV-7", Status.Paid, [new("Widget", 2, 3m)]);
    private const string Expected = "<main><h1>INV-7 Paid</h1>\n<ul><li>Widget x 2</li></ul></main>";

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(Root, "Sales"));
        Directory.CreateDirectory(Path.Combine(Root, "_Tenants", "acme"));
        File.WriteAllText(Path.Combine(Root, "Sales", "Invoice.sample.json"), "{}");
        File.WriteAllText(Path.Combine(Root, "Plain.cshtml"), "plain");
        File.WriteAllBytes(Path.Combine(Root, "logo.png"), [1]);
        File.WriteAllBytes(Path.Combine(Root, "_Tenants", "acme", "logo.png"), [2]);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ComponentReportTests).Assembly.GetName().Name,
            ContentRootPath = _temp.FullName,
            EnvironmentName = "Development", // validates scopes
        });
        builder.Logging.ClearProviders();
        builder.Services.AddScoped(_ => new Stamp("injected"));
        builder.Services.AddReportForge()
            .AddRazorReport<InvoiceReport>("Sales/Invoice.razor")
            .AddRazorReport<Helpers>("Helpers.razor")
            .AddRazorReport<Untyped>("Untyped.razor")
            .AddRazorReport<Slow>("Slow.razor")
            .AddRazorReport<ValueModel>("Value.razor");
        _app = builder.Build();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        _temp.Delete(recursive: true);
    }

    private static string Normalise(string html) => html.Replace("\r\n", "\n").Trim();

    [Fact]
    public async Task A_missing_model_is_an_error_for_a_component_that_needs_a_value()
    {
        await Assert.ThrowsAsync<ReportModelException>(() => Engine.RenderHtmlAsync("Value.razor", null));
        Assert.Contains("<p>5</p>", await Engine.RenderHtmlAsync("Value.razor", 5));
    }

    [Fact]
    public async Task A_typed_component_renders_with_its_layout_and_subcomponents()
    {
        var fromObject = await Engine.RenderHtmlAsync("Sales/Invoice.razor", Sample);
        var fromJson = await Engine.RenderHtmlFromJsonAsync("Sales/Invoice.razor",
            """{ "number": "INV-7", "status": "Paid", "lines": [ { "item": "Widget", "qty": 2, "price": 3 } ] }""");

        Assert.Equal(Expected, Normalise(fromObject));
        Assert.Equal(Expected, Normalise(fromJson));
    }

    [Fact]
    public async Task Components_can_inject_services_and_the_helper_follows_the_tenant()
    {
        var shared = await Engine.RenderHtmlAsync("Helpers.razor");
        var acme = await Engine.RenderHtmlAsync("Helpers.razor", null, new RenderOptions { Tenant = "acme" });

        Assert.Contains("<p>injected|none</p>", shared);
        Assert.Contains("data:image/png;base64,AQ==", shared);
        Assert.Contains("<p>injected|acme</p>", acme);
        Assert.Contains("data:image/png;base64,Ag==", acme);
        Assert.Contains("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"50\"", shared);
    }

    [Fact]
    public async Task Async_work_finishes_before_the_html_is_taken_and_text_is_encoded() =>
        Assert.Contains("<p>&lt;loaded&gt;</p>", await Engine.RenderHtmlAsync("Slow.razor"));

    [Fact]
    public async Task An_untyped_model_parameter_gets_a_dynamic_object() =>
        Assert.Contains("<p>hello</p>", await Engine.RenderHtmlFromJsonAsync("Untyped.razor", """{ "title": "hello" }"""));

    [Fact]
    public async Task Watermarks_apply_to_components_too() =>
        Assert.Contains("data-reportforge-watermark",
            await Engine.RenderHtmlAsync("Sales/Invoice.razor", Sample, new RenderOptions { Watermark = "DRAFT" }));

    [Fact]
    public async Task Models_that_do_not_fit_are_reported()
    {
        await Assert.ThrowsAsync<ReportModelException>(() => Engine.RenderHtmlAsync("Sales/Invoice.razor", "text"));
        await Assert.ThrowsAsync<ReportModelException>(() => Engine.RenderHtmlFromJsonAsync("Sales/Invoice.razor", "{ not json"));
        await Assert.ThrowsAsync<ReportModelException>(() => Engine.RenderHtmlAsync("Slow.razor", Sample));
        await Assert.ThrowsAsync<ReportModelException>(() => Engine.RenderHtmlFromJsonAsync("Slow.razor", """{ "a": 1 }"""));
        Assert.Contains("loaded", await Engine.RenderHtmlFromJsonAsync("Slow.razor", "{}"));
    }

    [Fact]
    public async Task Only_registered_names_render()
    {
        await Assert.ThrowsAsync<ReportNotFoundException>(() => Engine.RenderHtmlAsync("Other.razor"));
        await Assert.ThrowsAsync<ReportNotFoundException>(() => Engine.RenderHtmlAsync("sales/invoice.razor"));
        await Assert.ThrowsAsync<ReportPathException>(() => Engine.RenderHtmlAsync("../Sales/Invoice.razor"));
    }

    [Theory]
    [InlineData("Invoice")]
    [InlineData("/Invoice.razor")]
    [InlineData("a/../Invoice.razor")]
    [InlineData("_Tenants/acme/Invoice.razor")]
    [InlineData("a\\Invoice.razor")]
    public void Unsuitable_names_cannot_be_registered(string path) =>
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddReportForge().AddRazorReport<Slow>(path));

    [Fact]
    public void The_catalog_lists_components_beside_templates()
    {
        var reports = _app.Services.GetRequiredService<IReportCatalog>().GetReports();

        Assert.Equal(["Helpers.razor", "Plain.cshtml", "Sales/Invoice.razor", "Slow.razor", "Untyped.razor", "Value.razor"],
            reports.Select(r => r.RelativePath));
        var invoice = reports.Single(r => r.RelativePath == "Sales/Invoice.razor");
        Assert.Equal(("Invoice", "Frame", "Sales/Invoice.sample.json"), (invoice.DisplayName, invoice.Layout, invoice.SampleJsonPath));
    }
}
