using AspNet.Core.ReportForge.Authentication;

namespace Microsoft.AspNetCore.Builder;

/// <summary>Applies the ReportForge policies to endpoints.</summary>
public static class ReportForgeEndpointConventionBuilderExtensions
{
    /// <summary>Requires the ReportForge policy for <paramref name="surface"/> on the endpoints.</summary>
    public static TBuilder RequireReportForge<TBuilder>(this TBuilder builder, ReportForgeSurface surface)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(surface switch
        {
            ReportForgeSurface.Studio => ReportForgePolicies.Studio,
            ReportForgeSurface.Queue => ReportForgePolicies.Queue,
            ReportForgeSurface.Mcp => ReportForgePolicies.Mcp,
            _ => throw new ArgumentOutOfRangeException(nameof(surface)),
        });
}
