using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace AspNet.Core.ReportForge.Authentication;

public sealed partial class ReportForgeAuthenticationBuilder
{
    /// <summary>
    /// Registers <see cref="ReportForgeSchemes.Auto"/> once. Every <c>Add*</c> method that adds a scheme calls this;
    /// further calls do nothing. The selector reads the scheme registry per request, so it only forwards to schemes
    /// that exist whatever the order of the <c>Add*</c> calls. Auto is deliberately not recorded in the registry.
    /// </summary>
    internal ReportForgeAuthenticationBuilder EnsureAutoScheme()
    {
        if (Services.Any(d => d.ServiceType == typeof(AutoSchemeMarker))) return this;
        Services.AddSingleton<AutoSchemeMarker>();

        var registry = Registry;
        Authentication.AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, DenyAuthenticationHandler>(DenyAuthenticationHandler.SchemeName, null, _ => { });
        Authentication.AddPolicyScheme(ReportForgeSchemes.Auto, null, options =>
            options.ForwardDefaultSelector = context =>
            {
                var registered = registry.Schemes;
                var settings = context.RequestServices.GetRequiredService<IOptions<ReportForgeAuthenticationOptions>>().Value;

                if (registered.Contains(ReportForgeSchemes.ApiKey)
                    && context.Request.Headers.ContainsKey(settings.ApiKeyHeader))
                    return ReportForgeSchemes.ApiKey;

                var authorization = context.Request.Headers[HeaderNames.Authorization].ToString();
                if (registered.Contains(ReportForgeSchemes.Bearer)
                    && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                    return ReportForgeSchemes.Bearer;
                if (registered.Contains(ReportForgeSchemes.Basic)
                    && authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
                    return ReportForgeSchemes.Basic;

                if (registered.Contains(ReportForgeSchemes.Cookie)) return ReportForgeSchemes.Cookie;
                // No cookie scheme: any registered scheme beats an unresolvable one.
                return registered.FirstOrDefault() ?? DenyAuthenticationHandler.SchemeName;
            });
        return this;
    }
}
