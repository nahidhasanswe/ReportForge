namespace AspNet.Core.ReportForge;

/// <summary>Settings for one render, for HTML and PDF alike.</summary>
public record RenderOptions
{
    /// <summary>
    /// Uses the files in <c>_Tenants/{Tenant}/</c> where they exist, in place of the shared ones: templates,
    /// layouts and partials referred to by name, stylesheets, images and fonts. Letters, digits, '-' and '_'.
    /// Take it from the signed-in user, not from something the caller can freely choose.
    /// </summary>
    public string? Tenant { get; init; }

    /// <summary>
    /// Text printed diagonally across every page, for example <c>DRAFT</c>. Null uses
    /// <see cref="ReportForgeOptions.Watermark"/>; an empty string means none.
    /// </summary>
    public string? Watermark { get; init; }

    /// <summary>Overrides <see cref="ReportForgeOptions.InlineLocalAssets"/> for this render.</summary>
    public bool? InlineLocalAssets { get; init; }
}
