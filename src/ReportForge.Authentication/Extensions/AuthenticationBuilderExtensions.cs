using AspNet.Core.ReportForge;
using AspNet.Core.ReportForge.Authentication;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers ReportForge authentication.</summary>
public static class ReportForgeAuthenticationServiceCollectionExtensions
{
    /// <summary>
    /// Adds ASP.NET Core authentication and authorization for ReportForge and returns a builder for its schemes.
    /// Registers the claims-based <see cref="IReportUserAccessor"/>, replacing the default one.
    /// </summary>
    public static ReportForgeAuthenticationBuilder AddReportForgeAuthentication(
        this IServiceCollection services, Action<ReportForgeAuthenticationOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = services.AddOptions<ReportForgeAuthenticationOptions>();
        if (configure is not null) options.Configure(configure);
        options.Validate(o => { o.Validate(); return true; }).ValidateOnStart();

        services.AddHttpContextAccessor();
        services.AddAuthorization();
        // Replace, not TryAdd: the queue registers a fallback accessor, and the order of the two calls is up to the host.
        services.Replace(ServiceDescriptor.Singleton<IReportUserAccessor, ReportForgeClaimsUserAccessor>());

        // One registry per collection, so calling this twice adds schemes to the same builder state.
        var registry = (ReportForgeSchemeRegistry?)services.FirstOrDefault(d => d.ServiceType == typeof(ReportForgeSchemeRegistry))?.ImplementationInstance;
        if (registry is null)
        {
            registry = new ReportForgeSchemeRegistry();
            services.AddSingleton(registry);
        }

        return new ReportForgeAuthenticationBuilder(services, services.AddAuthentication(), registry);
    }
}
