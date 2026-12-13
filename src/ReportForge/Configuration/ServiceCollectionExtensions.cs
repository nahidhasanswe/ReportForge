using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using AspNet.Core.ReportForge;
using AspNet.Core.ReportForge.Assets;
using AspNet.Core.ReportForge.Compilation;
using AspNet.Core.ReportForge.Discovery;
using AspNet.Core.ReportForge.Preview;
using AspNet.Core.ReportForge.Rendering;
using AspNet.Core.ReportForge.Security;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers ReportForge.</summary>
public static class ReportForgeServiceCollectionExtensions
{
    /// <summary>
    /// Adds the report engine. Requires an ASP.NET Core host. For PDF output also add a converter, for example
    /// <c>AddPlaywrightPdfConverter()</c> from the AspNet.Core.ReportForge.Playwright package.
    /// Templates are compiled with MVC's Razor, so this also calls <c>AddControllersWithViews</c> and
    /// <c>AddRazorRuntimeCompilation</c> on the host's services: the host's own MVC views are affected by them
    /// (runtime compilation of its <c>.cshtml</c> files) and its MVC settings are shared. Options are validated when
    /// the host starts.
    /// </summary>
    public static IReportForgeBuilder AddReportForge(
        this IServiceCollection services, Action<ReportForgeOptions>? configure = null)
    {
        var options = services.AddOptions<ReportForgeOptions>()
            .Validate(o => !string.IsNullOrWhiteSpace(o.ReportsDirectory), "ReportsDirectory must be set.")
            .Validate(o => o.MaxConcurrentPdfRenders > 0, "MaxConcurrentPdfRenders must be at least 1.")
            .Validate(o => o.PdfTimeout > TimeSpan.Zero, "PdfTimeout must be positive.")
            .Validate(o => o.PollingInterval > TimeSpan.Zero, "PollingInterval must be positive.")
            .Validate(o => o.WatcherDebounce > TimeSpan.Zero, "WatcherDebounce must be positive.")
            .ValidateOnStart();
        if (configure is not null) options.Configure(configure);

        services.TryAddSingleton(sp => new ReportPathResolver(Path.GetFullPath(
            sp.GetRequiredService<IOptions<ReportForgeOptions>>().Value.ReportsDirectory,
            sp.GetRequiredService<IHostEnvironment>().ContentRootPath)));

        services.TryAddSingleton<ReportFileWatcher>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReportFileKind, RazorReportFileKind>());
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
