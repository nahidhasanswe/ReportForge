using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ReportForge;
using ReportForge.Assets;
using ReportForge.Compilation;
using ReportForge.Discovery;
using ReportForge.Preview;
using ReportForge.Rendering;
using ReportForge.Security;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers ReportForge.</summary>
public static class ReportForgeServiceCollectionExtensions
{
    /// <summary>
    /// Adds the report engine. Requires an ASP.NET Core host. For PDF output also add a converter, for example
    /// <c>AddPlaywrightPdfConverter()</c> from the ReportForge.Playwright package.
    /// </summary>
    public static IReportForgeBuilder AddReportForge(
        this IServiceCollection services, Action<ReportForgeOptions>? configure = null)
    {
        var options = services.AddOptions<ReportForgeOptions>()
            .Validate(o => !string.IsNullOrWhiteSpace(o.ReportsDirectory), "ReportsDirectory must be set.")
            .Validate(o => o.MaxConcurrentPdfRenders > 0, "MaxConcurrentPdfRenders must be at least 1.")
            .Validate(o => o.PdfTimeout > TimeSpan.Zero, "PdfTimeout must be positive.")
            .Validate(o => o.PollingInterval > TimeSpan.Zero, "PollingInterval must be positive.")
            .Validate(o => o.WatcherDebounce > TimeSpan.Zero, "WatcherDebounce must be positive.");
        if (configure is not null) options.Configure(configure);

        services.TryAddSingleton(sp => new ReportPathResolver(Path.GetFullPath(
            sp.GetRequiredService<IOptions<ReportForgeOptions>>().Value.ReportsDirectory,
            sp.GetRequiredService<IHostEnvironment>().ContentRootPath)));

        services.TryAddSingleton<ReportFileWatcher>();
        services.TryAddSingleton<IReportCatalog, FileSystemReportCatalog>();
        RuntimeRazorTemplateCompiler.Register(services);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReportRenderer, RazorFileRenderer>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReportRenderer, RazorComponentRenderer>());
        services.TryAddSingleton<ComponentReports>();
        services.TryAddScoped<ReportRenderContext>();
        services.TryAddSingleton<IReportAssetProvider, ReportAssetProvider>();
        services.TryAddSingleton<AssetInliner>();
        services.TryAddTransient(sp => new ReportRazorHelper(
            sp.GetRequiredService<IReportAssetProvider>(), sp.GetRequiredService<ReportRenderContext>()));
        services.TryAddSingleton<StudioFileService>();
        services.TryAddSingleton<IReportEngine, ReportEngine>();
        return new ReportForgeBuilder(services);
    }
}
