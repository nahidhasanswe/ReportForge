using Microsoft.Extensions.DependencyInjection;

namespace AspNet.Core.ReportForge;

internal sealed record ReportForgeBuilder(IServiceCollection Services) : IReportForgeBuilder;
