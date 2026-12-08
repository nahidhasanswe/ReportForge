using Microsoft.AspNetCore.Components;
using AspNet.Core.ReportForge;
using AspNet.Core.ReportForge.Rendering;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers compiled components as reports.</summary>
public static class ReportForgeRazorReportExtensions
{
    /// <summary>
    /// Makes a component renderable as a report. It receives the model in a <c>[Parameter]</c> property named
    /// <c>Model</c>. Its relative addresses, and its <c>.sample.json</c>, are looked up in the matching folder of
    /// the reports directory.
    /// </summary>
    /// <param name="builder">From <c>AddReportForge</c>.</param>
    /// <param name="reportPath">The name to render it by, for example <c>Monthly/Summary.razor</c>.</param>
    public static IReportForgeBuilder AddRazorReport<TComponent>(this IReportForgeBuilder builder, string reportPath)
        where TComponent : IComponent
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);

        var parts = reportPath.Split('/');
        if (!reportPath.EndsWith(".razor", StringComparison.Ordinal) || reportPath.Contains('\\') || reportPath.Contains(':') ||
            parts.Any(part => part.Length == 0 || part[0] is '.' or '_'))
        {
            throw new ArgumentException(
                $"'{reportPath}' must be a relative path ending in .razor, with no part starting with '.' or '_'.",
                nameof(reportPath));
        }

        builder.Services.AddSingleton(new ComponentReport(reportPath, typeof(TComponent)));
        return builder;
    }
}
