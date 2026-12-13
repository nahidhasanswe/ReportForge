using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using AspNet.Core.ReportForge;
using AspNet.Core.ReportForge.Excel;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers Excel reports.</summary>
public static class ExcelReportForgeBuilderExtensions
{
    /// <summary>
    /// Adds Excel (<c>.xlsx</c>) reports. Options are validated when the host starts, so that a setting that cannot work
    /// stops the application then, not at the first request. Calling it more than once adds to the same settings.
    /// </summary>
    /// <param name="builder">The ReportForge builder.</param>
    /// <param name="configure">Limits and number and date rules. The defaults suit most reports.</param>
    public static IReportForgeBuilder AddExcelReports(
        this IReportForgeBuilder builder, Action<ExcelReportOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;

        var options = services.AddOptions<ExcelReportOptions>().ValidateOnStart();
        if (configure is not null) options.Configure(configure);
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<ExcelReportOptions>, ExcelReportOptionsValidator>());

        services.TryAddSingleton(sp => ExcelLimits.From(sp.GetRequiredService<IOptions<ExcelReportOptions>>().Value));
        services.TryAddSingleton<TemplatePackageInspector>();
        services.TryAddSingleton<IExcelTemplateEngine, ClosedXmlTemplateEngine>();
        services.TryAddSingleton<TemplateStore>();
        services.TryAddSingleton<IMemoryLoad, GcMemoryLoad>();
        services.TryAddSingleton<IExcelReportEngine, ExcelReportEngine>();

        return builder;
    }
}
