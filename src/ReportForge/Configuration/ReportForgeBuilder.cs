using Microsoft.Extensions.DependencyInjection;

namespace ReportForge;

internal sealed record ReportForgeBuilder(IServiceCollection Services) : IReportForgeBuilder;
