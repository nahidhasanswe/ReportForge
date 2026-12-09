using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using AspNet.Core.ReportForge;
using AspNet.Core.ReportForge.Data;
using AspNet.Core.ReportForge.Security;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers stored procedure reporting.</summary>
public static class ReportForgeEfCoreServiceCollectionExtensions
{
    /// <summary>
    /// Adds <see cref="IStoredProcedureExecutor"/> for <typeparamref name="TContext"/>. Call
    /// <c>AddReportForge</c> and register the context as well.
    /// </summary>
    /// <remarks>
    /// One context serves all reports. A call for a different context type than an earlier one throws, instead of
    /// being ignored and leaving the reports on the first context. Calling it again for the same type does nothing.
    /// </remarks>
    /// <param name="services">The application's services.</param>
    /// <param name="allowSpExecutionInPreview">
    /// Shows <b>Run SP</b> in the preview studio, in Development only. Anyone who can use the studio can then run
    /// the procedures named in <c>.sp.json</c> files with any parameter values and see the results. Changes are
    /// rolled back, but give the context a login that can only read where you can.
    /// </param>
    public static IServiceCollection AddReportForgeEfCore<TContext>(
        this IServiceCollection services, bool allowSpExecutionInPreview = false)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.FirstOrDefault(d => d.ServiceType == typeof(Registered))?.ImplementationInstance is Registered earlier)
        {
            if (earlier.Context == typeof(TContext)) return services;
            throw new InvalidOperationException(
                $"AddReportForgeEfCore<{typeof(TContext).Name}> was called after AddReportForgeEfCore<{earlier.Context.Name}>. " +
                "Stored procedure reports use one DbContext; the second registration would have been ignored.");
        }
        services.AddSingleton(new Registered(typeof(TContext)));
        services.TryAddScoped<IStoredProcedureExecutor>(sp => new EfStoredProcedureExecutor<TContext>(
            sp.GetRequiredService<TContext>(), sp.GetRequiredService<ReportPathResolver>()));
        services.TryAddScoped<ISpSchemaInspector>(sp => new SpSchemaInspector<TContext>(sp.GetRequiredService<TContext>()));
        services.TryAddScoped<ISpPreviewHandler>(sp => new SpPreviewHandler<TContext>(
            sp.GetRequiredService<TContext>(), sp.GetRequiredService<IStoredProcedureExecutor>(),
            sp.GetRequiredService<IReportEngine>(), allowSpExecutionInPreview,
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("AspNet.Core.ReportForge.Studio")));
        return services;
    }

    // Remembers which context the registration was made for.
    private sealed record Registered(Type Context);
}
