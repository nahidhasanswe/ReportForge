using Microsoft.Extensions.DependencyInjection.Extensions;
using AspNet.Core.ReportForge.Access;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using AspNet.Core.ReportForge;
using AspNet.Core.ReportForge.Queue;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers background reports.</summary>
public static class ReportForgeQueueExtensions
{
    /// <summary>
    /// Adds <see cref="IReportQueue"/> and the worker that serves it. To use other storage, register your own
    /// <see cref="IReportJobStore"/> or <see cref="IReportBlobStore"/> before calling this.
    /// </summary>
    public static IReportForgeBuilder AddBackgroundReportQueue(
        this IReportForgeBuilder builder, Action<ReportQueueOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;

        var options = services.AddOptions<ReportQueueOptions>()
            .Validate(o => o.Capacity > 0 && o.MaxPendingJobsPerOwner > 0 && o.MaxStoredJobsPerOwner > 0,
                "Capacity and the per-owner limits must be at least 1.")
            .Validate(o => o.Workers is null or > 0, "Workers must be at least 1.")
            .Validate(o => o.MaxRequestModelLength > 0, "MaxRequestModelLength must be at least 1.")
            .Validate(o => o.Retention > TimeSpan.Zero && o.PdfTimeout > TimeSpan.Zero && o.ExcelTimeout > TimeSpan.Zero,
                "Retention, PdfTimeout and ExcelTimeout must be positive.")
            .Validate(o => o.ExcelTimeout <= TimeSpan.FromMinutes(30),
                "ExcelTimeout must be positive and at most 30 minutes.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.ResultsDirectory), "ResultsDirectory must be set.")
            .Validate(o => o.PollInterval > TimeSpan.Zero && o.LeaseDuration > o.PollInterval,
                "PollInterval must be positive and shorter than LeaseDuration.")
            .Validate(o => o.MaxAttempts > 0, "MaxAttempts must be at least 1.")
            .ValidateOnStart();
        if (configure is not null) options.Configure(configure);

        services.AddHttpContextAccessor();
        services.TryAddSingleton<IReportUserAccessor, ClaimsReportUserAccessor>();
        services.TryAddSingleton<IReportJobStore, InMemoryReportJobStore>();
        services.TryAddSingleton<IReportBlobStore>(sp => new FileReportBlobStore(Path.GetFullPath(
            sp.GetRequiredService<IOptions<ReportQueueOptions>>().Value.ResultsDirectory,
            sp.GetRequiredService<IHostEnvironment>().ContentRootPath)));
        services.TryAddSingleton<ReportQueue>();
        services.TryAddSingleton<IReportQueue>(sp => sp.GetRequiredService<ReportQueue>());
        services.AddHostedService<ReportBackgroundWorker>();
        return builder;
    }
}
