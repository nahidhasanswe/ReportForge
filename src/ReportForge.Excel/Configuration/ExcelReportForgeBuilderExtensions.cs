using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using AspNet.Core.ReportForge;
using AspNet.Core.ReportForge.Discovery;
using AspNet.Core.ReportForge.Preview;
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
        services.TryAddSingleton<JsonModelBinder>();
        services.TryAddSingleton<ExcelModelRegistry>();
        services.TryAddSingleton<IMemoryLoad, GcMemoryLoad>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReportFileKind, ExcelReportFileKind>());
        services.TryAddSingleton<ExcelReportEngine>();
        services.TryAddSingleton<IExcelReportEngine>(sp => sp.GetRequiredService<ExcelReportEngine>());
        services.TryAddSingleton<IExcelExportEngine>(sp => sp.GetRequiredService<ExcelReportEngine>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStudioFormat, ExcelStudioFormat>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<AspNet.Core.ReportForge.Testing.IReportFormatVerifier, ExcelFormatVerifier>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<AspNet.Core.ReportForge.Testing.IReportFormatSummary, ExcelFormatSummary>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<AspNet.Core.ReportForge.Testing.IReportFormatEditor, ExcelTemplateEditor>());

        return builder;
    }

    /// <summary>
    /// Says which .NET type the JSON for a template is read into. The JSON is then bound with the same rules as for Razor
    /// reports (<c>required</c>, <c>[JsonRequired]</c>, and <see cref="JsonModelBinding"/>), and the template reads the
    /// type's public properties. Without it, JSON is checked against the names the template uses.
    /// </summary>
    /// <typeparam name="TModel">The type of the report's data.</typeparam>
    /// <param name="builder">The ReportForge builder.</param>
    /// <param name="path">The template, relative to the reports directory, for example <c>Sales/Monthly.xlsx</c>.</param>
    public static IReportForgeBuilder AddExcelReport<TModel>(this IReportForgeBuilder builder, string path)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The template must be an .xlsx file.", nameof(path));
        if (Path.IsPathRooted(path) || path.Split('/', '\\').Contains(".."))
            throw new ArgumentException("The path must be inside the reports directory.", nameof(path));

        builder.Services.AddSingleton(new ExcelModelRegistration(path, typeof(TModel)));
        builder.Services.TryAddSingleton<ExcelModelRegistry>();
        return builder;
    }
}
