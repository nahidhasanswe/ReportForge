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

    /// <summary>
    /// Keeps background report jobs in <typeparamref name="TContext"/>. Call it <b>before</b>
    /// <c>AddBackgroundReportQueue</c>, which otherwise keeps the in-memory store without saying so. Call
    /// <c>modelBuilder.ApplyReportForgeJobs()</c> in the context and add a migration for the tables.
    /// </summary>
    /// <param name="services">The application's services.</param>
    /// <param name="durable">
    /// False keeps the records only: a job still waiting or running when the application stops is reported as failed
    /// after it starts again. True makes the database the queue, so that such a job is run again, by this application
    /// or another one using the same database (SQL Server). The data of each job is stored until it finishes, and a
    /// model passed as an object is stored as JSON. See <see cref="ReportQueueOptions.Durable"/>.
    /// </param>
    public static IServiceCollection AddReportForgeEfCoreJobStore<TContext>(
        this IServiceCollection services, bool durable = false)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IReportJobStore, EfReportJobStore<TContext>>();
        if (durable) services.Configure<ReportQueueOptions>(o => o.Durable = true);
        return services;
    }

    // Remembers which context the registration was made for.
    private sealed record Registered(Type Context);
}
