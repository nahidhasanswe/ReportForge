using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ReportForge;
using ReportForge.Compilation;
using ReportForge.Rendering;
using ReportForge.Security;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers ReportForge.</summary>
public static class ReportForgeServiceCollectionExtensions
{
    /// <summary>Adds the report engine. Requires an ASP.NET Core host.</summary>
    public static IServiceCollection AddReportForge(
        this IServiceCollection services, Action<ReportForgeOptions>? configure = null)
    {
        var options = services.AddOptions<ReportForgeOptions>()
            .Validate(o => !string.IsNullOrWhiteSpace(o.ReportsDirectory), "ReportsDirectory must be set.");
        if (configure is not null) options.Configure(configure);

        services.TryAddSingleton(sp => new ReportPathResolver(Path.GetFullPath(
            sp.GetRequiredService<IOptions<ReportForgeOptions>>().Value.ReportsDirectory,
            sp.GetRequiredService<IHostEnvironment>().ContentRootPath)));

        RuntimeRazorTemplateCompiler.Register(services);

        services.TryAddSingleton<RazorFileRenderer>();
        services.TryAddSingleton<IReportEngine, ReportEngine>();
        return services;
    }
}
