using Microsoft.AspNetCore.Mvc.Razor;
using AspNet.Core.ReportForge.Security;

namespace AspNet.Core.ReportForge.Compilation;

/// <summary>
/// Lets reports refer to layouts and partials by name. Applies only while a report renders,
/// so the host's own views are unaffected.
/// </summary>
internal sealed class ReportViewLocationExpander : IViewLocationExpander
{
    /// <summary>HttpContext.Items key holding the folder of the report being rendered.</summary>
    internal static readonly object FolderKey = new();
    /// <summary>HttpContext.Items key holding the tenant of the current render, if any.</summary>
    internal static readonly object TenantKey = new();
    private const string ValueKey = "reportforge-folder";
    private const string TenantValueKey = "reportforge-tenant";

    public void PopulateValues(ViewLocationExpanderContext context)
    {
        // Values are part of the view lookup cache key.
        if (context.ActionContext.HttpContext.Items[FolderKey] is string folder)
            context.Values[ValueKey] = folder;
        if (context.ActionContext.HttpContext.Items[TenantKey] is string tenant)
            context.Values[TenantValueKey] = tenant;
    }

    public IEnumerable<string> ExpandViewLocations(ViewLocationExpanderContext context, IEnumerable<string> viewLocations)
    {
        if (!context.Values.TryGetValue(ValueKey, out var folder)) return viewLocations;

        const string root = RuntimeRazorTemplateCompiler.Prefix;
        string[] locations = [$"{folder}{{0}}.cshtml", "_Partials/{0}.cshtml", "_Layouts/{0}.cshtml"];
        var shared = locations.Select(location => $"{root}/{location}");
        return context.Values.TryGetValue(TenantValueKey, out var tenant)
            ? [.. locations.Select(location => $"{root}/{Tenants.PathFor(tenant!, location)}"), .. shared]
            : shared;
    }
}
