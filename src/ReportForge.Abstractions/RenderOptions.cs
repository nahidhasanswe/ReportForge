namespace AspNet.Core.ReportForge;

/// <summary>How strictly JSON is matched to a template's typed <c>@model</c>. Templates without <c>@model</c> are not affected.</summary>
public enum JsonModelBinding
{
    /// <summary>
    /// The same completeness rules as for object data: a constructor value, a <c>required</c> or
    /// <c>[JsonRequired]</c> member, and a settable property of a value type that may not be null (a number, date or
    /// flag) must be in the JSON, so that a misspelt or missing column is an error rather than a 0 on the document.
    /// Members the model does not have are ignored. The default.
    /// </summary>
    Complete,

    /// <summary>
    /// As <see cref="Complete"/>, and members that the model does not have are an error too, which also catches a
    /// misspelt optional column. Used by <c>ReportVerifier</c>.
    /// </summary>
    Exact,

    /// <summary>
    /// Whatever is missing is left at its default, so that hand-typed JSON can be tried out piece by piece. Used by the
    /// preview studio. Never use it for documents that matter: a missing number prints as 0.
    /// </summary>
    Lenient,
}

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

    /// <summary>
    /// How JSON given to the <c>...FromJson...</c> methods is matched to a typed <c>@model</c>. The default is
    /// <see cref="JsonModelBinding.Complete"/>. Has no effect on object models.
    /// </summary>
    public JsonModelBinding JsonBinding { get; init; }
}
