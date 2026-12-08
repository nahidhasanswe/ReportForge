using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace AspNet.Core.ReportForge.Tests;

/// <summary>This project references only the core library, as an application without PDF output would.</summary>
public sealed class PackageSplitTests : IAsyncLifetime
{
    private readonly ReportFixture _fixture = new();

    public Task InitializeAsync() => _fixture.InitializeAsync();
    public Task DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public void Core_and_contracts_do_not_depend_on_a_browser()
    {
        var core = typeof(AspNet.Core.ReportForge.Rendering.ReportEngine).Assembly;
        var references = core.GetReferencedAssemblies().Concat(typeof(IReportEngine).Assembly.GetReferencedAssemblies());

        Assert.DoesNotContain(references, a => a.Name!.Contains("Playwright"));
        Assert.False(File.Exists(Path.Combine(AppContext.BaseDirectory, "Microsoft.Playwright.dll")));
    }

    [Fact]
    public async Task Pdf_without_a_converter_says_what_to_add()
    {
        var ex = await Assert.ThrowsAsync<ReportPdfException>(() => _fixture.Engine.RenderPdfAsync("ByName.cshtml"));

        Assert.Contains("AddPlaywrightPdfConverter", ex.Message);
    }

    [Fact]
    public async Task An_unknown_kind_of_report_is_refused() =>
        await Assert.ThrowsAsync<ReportPathException>(() => _fixture.Engine.RenderHtmlAsync("Report.txt"));

    [Fact]
    public async Task A_later_renderer_takes_over_the_paths_it_accepts()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddReportForge(o => o.ReportsDirectory = _fixture.Root).Services
            .AddSingleton<IReportRenderer, TextRenderer>();
        await using var app = builder.Build();

        var html = await app.Services.GetRequiredService<IReportEngine>().RenderHtmlAsync("Report.txt");

        Assert.Equal("from the text renderer", html);
    }

    private sealed class TextRenderer : IReportRenderer
    {
        public bool CanRender(string reportPath) => reportPath.EndsWith(".txt", StringComparison.Ordinal);

        public Task<RenderedReport> RenderAsync(string reportPath, object? model, RenderOptions options,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new RenderedReport("from the text renderer", reportPath));

        public Task<RenderedReport> RenderFromJsonAsync(string reportPath, string json, RenderOptions options,
            CancellationToken cancellationToken = default) =>
            RenderAsync(reportPath, json, options, cancellationToken);
    }
}
