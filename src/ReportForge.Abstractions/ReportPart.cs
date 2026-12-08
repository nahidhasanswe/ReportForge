namespace AspNet.Core.ReportForge;

/// <summary>One report inside a merged PDF.</summary>
/// <param name="ReportPath">Path relative to the reports directory.</param>
/// <param name="Model">The .NET object used as the model. Leave null when <see cref="Json"/> is set.</param>
/// <param name="Options">Page settings for this part; parts may differ in size and orientation.</param>
public sealed record ReportPart(string ReportPath, object? Model = null, PdfRenderOptions? Options = null)
{
    /// <summary>A JSON document used as the model instead of <see cref="Model"/>.</summary>
    public string? Json { get; init; }
}
