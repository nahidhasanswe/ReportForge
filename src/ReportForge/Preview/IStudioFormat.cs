using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AspNet.Core.ReportForge.Preview;

/// <summary>
/// How the studio previews a report that is not HTML, and the extra endpoints it needs. Registered by the package that
/// renders that format; the endpoints go on the studio's own group, so its access and cross-site checks apply to them.
/// </summary>
internal interface IStudioFormat
{
    /// <summary>The kind of report this handles.</summary>
    ReportFormat Format { get; }

    /// <summary>Adds the format's own endpoints to the studio group.</summary>
    void Map(RouteGroupBuilder group);

    /// <summary>Answers <c>/api/render</c> for a report of this format.</summary>
    Task<IResult> PreviewAsync(RenderRequest request, ReportDescriptor report, HttpContext http);
}
