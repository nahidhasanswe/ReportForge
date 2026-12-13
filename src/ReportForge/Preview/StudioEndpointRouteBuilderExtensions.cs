using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using AspNet.Core.ReportForge.Preview;

namespace Microsoft.AspNetCore.Builder;

/// <summary>Adds the preview studio.</summary>
public static class ReportForgeStudioEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps the preview studio. It renders reports with caller-supplied data and writes sample files, so:
    /// without an authorization policy it only works in the Development environment and, unless
    /// <c>StudioAllowRemoteAccess</c> is set, only from this machine. Elsewhere call
    /// <c>RequireAuthorization(...)</c> on the result, using a browser sign-in scheme such as cookies.
    /// </summary>
    public static IEndpointConventionBuilder MapReportForgeStudio(
        this IEndpointRouteBuilder endpoints, string path = "/report-studio")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        if (endpoints.ServiceProvider.GetService<AspNet.Core.ReportForge.IReportEngine>() is null)
            throw new InvalidOperationException("Call services.AddReportForge() before MapReportForgeStudio().");

        var group = endpoints.MapGroup(path).ExcludeFromDescription();
        group.AddEndpointFilter<StudioAccessFilter>();
        StudioEndpoints.Map(group, "/" + path.Trim('/'), endpoints.ServiceProvider.GetServices<IStudioFormat>());
        return group;
    }
}
