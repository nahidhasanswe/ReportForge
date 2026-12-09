using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AspNet.Core.ReportForge.Authentication;

public sealed partial class ReportForgeAuthenticationBuilder
{
    /// <summary>
    /// Adds HTTP basic authentication (<see cref="ReportForgeSchemes.Basic"/>) checked by <paramref name="validator"/>.
    /// Requests over plain HTTP are refused unless <see cref="ReportForgeAuthenticationOptions.AllowInsecureBasicAuth"/> is set.
    /// </summary>
    public ReportForgeAuthenticationBuilder AddBasic(IBasicCredentialValidator validator, Action<BasicAuthenticationOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(validator);
        Services.TryAddSingleton(validator);
        return AddBasicScheme(configure);
    }

    /// <summary>
    /// Adds HTTP basic authentication with a validator type resolved from the container. It is registered as a
    /// singleton here if no <see cref="IBasicCredentialValidator"/> is registered yet.
    /// </summary>
    public ReportForgeAuthenticationBuilder AddBasic<TValidator>(Action<BasicAuthenticationOptions>? configure = null)
        where TValidator : class, IBasicCredentialValidator
    {
        Services.TryAddSingleton<IBasicCredentialValidator, TValidator>();
        return AddBasicScheme(configure);
    }

    private ReportForgeAuthenticationBuilder AddBasicScheme(Action<BasicAuthenticationOptions>? configure)
    {
        Authentication.AddScheme<BasicAuthenticationOptions, BasicAuthenticationHandler>(ReportForgeSchemes.Basic, configure);
        Registry.Add(ReportForgeSchemes.Basic);
        return EnsureAutoScheme();
    }
}
