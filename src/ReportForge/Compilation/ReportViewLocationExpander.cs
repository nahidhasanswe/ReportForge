using Microsoft.AspNetCore.Mvc.Razor;

namespace ReportForge.Compilation;

/// <summary>
/// Lets reports refer to layouts and partials by name. Applies only while a report renders,
/// so the host's own views are unaffected.
/// </summary>
internal sealed class ReportViewLocationExpander : IViewLocationExpander
{
    /// <summary>HttpContext.Items key holding the folder of the report being rendered.</summary>
    internal static readonly object FolderKey = new();
    private const string ValueKey = "reportforge-folder";

    public void PopulateValues(ViewLocationExpanderContext context)
    {
        // Values are part of the view lookup cache key.
        if (context.ActionContext.HttpContext.Items[FolderKey] is string folder)
            context.Values[ValueKey] = folder;
    }

    public IEnumerable<string> ExpandViewLocations(ViewLocationExpanderContext context, IEnumerable<string> viewLocations)
    {
        if (!context.Values.TryGetValue(ValueKey, out var folder)) return viewLocations;

        const string root = RuntimeRazorTemplateCompiler.Prefix;
        return
        [
            $"{root}/{folder}{{0}}.cshtml",
            $"{root}/_Partials/{{0}}.cshtml",
            $"{root}/_Layouts/{{0}}.cshtml",
        ];
    }
}
