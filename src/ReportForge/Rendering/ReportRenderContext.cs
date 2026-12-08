namespace AspNet.Core.ReportForge.Rendering;

/// <summary>What is being rendered, for services used by templates. One per render scope.</summary>
internal sealed class ReportRenderContext
{
    public string? Tenant { get; set; }
}
