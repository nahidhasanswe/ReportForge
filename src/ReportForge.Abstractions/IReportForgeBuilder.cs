using Microsoft.Extensions.DependencyInjection;

namespace AspNet.Core.ReportForge;

/// <summary>Returned by <c>AddReportForge</c> so that add-on packages can extend it.</summary>
public interface IReportForgeBuilder
{
    /// <summary>The application's services.</summary>
    IServiceCollection Services { get; }
}
