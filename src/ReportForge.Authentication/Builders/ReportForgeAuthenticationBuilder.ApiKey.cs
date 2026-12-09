using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AspNet.Core.ReportForge.Authentication;

public sealed partial class ReportForgeAuthenticationBuilder
{
    /// <summary>
    /// Adds the API key scheme (<see cref="ReportForgeSchemes.ApiKey"/>) with the built-in <see cref="ConfigurationApiKeyValidator"/>.
    /// The header comes from <see cref="ReportForgeAuthenticationOptions.ApiKeyHeader"/>.
    /// </summary>
    /// <param name="configureKeys">Lists the accepted keys. Hashes by default; see <see cref="ReportForgeAuthenticationOptions.HashApiKeys"/>.</param>
    /// <param name="configure">Further scheme settings.</param>
    public ReportForgeAuthenticationBuilder AddApiKey(
        Action<ConfigurationApiKeyOptions>? configureKeys = null, Action<ApiKeyAuthenticationOptions>? configure = null)
    {
        var keys = Services.AddOptions<ConfigurationApiKeyOptions>();
        if (configureKeys is not null) keys.Configure(configureKeys);
        Services.TryAddSingleton<IApiKeyValidator, ConfigurationApiKeyValidator>();
        return AddApiKeyScheme(configure);
    }

    /// <summary>Adds the API key scheme with your own <see cref="IApiKeyValidator"/>, registered as a singleton unless you registered one already.</summary>
    /// <typeparam name="TValidator">The validator type.</typeparam>
    /// <param name="configure">Further scheme settings.</param>
    public ReportForgeAuthenticationBuilder AddApiKey<TValidator>(Action<ApiKeyAuthenticationOptions>? configure = null)
        where TValidator : class, IApiKeyValidator
    {
        Services.TryAddSingleton<IApiKeyValidator, TValidator>();
        return AddApiKeyScheme(configure);
    }

    private ReportForgeAuthenticationBuilder AddApiKeyScheme(Action<ApiKeyAuthenticationOptions>? configure)
    {
        Authentication.AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>(ReportForgeSchemes.ApiKey, configure);
        Registry.Add(ReportForgeSchemes.ApiKey);
        return this;
    }
}
