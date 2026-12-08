using Microsoft.Extensions.DependencyInjection.Extensions;
using AspNet.Core.ReportForge;
using AspNet.Core.ReportForge.Pdf;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers the Chromium PDF converter.</summary>
public static class PlaywrightReportForgeBuilderExtensions
{
    /// <summary>
    /// Produces PDFs with an in-process headless Chromium. Replaces any converter registered earlier.
    /// Chromium must be installed once per machine, see <see cref="ReportForgeBrowser.Install"/>.
    /// </summary>
    public static IReportForgeBuilder AddPlaywrightPdfConverter(
        this IReportForgeBuilder builder, Action<PlaywrightPdfOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var options = builder.Services.AddOptions<PlaywrightPdfOptions>();
        if (configure is not null) options.Configure(configure);

        builder.Services.TryAddSingleton<ChromiumBrowserProvider>();
        builder.Services.Replace(ServiceDescriptor.Singleton<IPdfConverter, PlaywrightPdfConverter>());
        return builder;
    }
}
