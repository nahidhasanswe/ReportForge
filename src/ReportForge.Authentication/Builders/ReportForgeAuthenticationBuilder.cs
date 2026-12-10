using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AspNet.Core.ReportForge.Authentication;

/// <summary>
/// Adds authentication schemes for ReportForge. Each method registers a scheme and records its name, so the default
/// policies only list schemes that exist.
/// </summary>
public sealed partial class ReportForgeAuthenticationBuilder
{
    internal ReportForgeAuthenticationBuilder(IServiceCollection services, AuthenticationBuilder authentication, ReportForgeSchemeRegistry registry)
    {
        Services = services;
        Authentication = authentication;
        Registry = registry;
    }

    /// <summary>The service collection, for further registrations.</summary>
    public IServiceCollection Services { get; }

    /// <summary>The ASP.NET Core authentication builder underneath, for schemes ReportForge has no method for.</summary>
    public AuthenticationBuilder Authentication { get; }

    internal ReportForgeSchemeRegistry Registry { get; }

    /// <summary>Adds the studio session cookie scheme (<see cref="ReportForgeSchemes.Cookie"/>).</summary>
    public ReportForgeAuthenticationBuilder AddCookie(Action<CookieAuthenticationOptions>? configure = null)
    {
        Authentication.AddCookie(ReportForgeSchemes.Cookie, options =>
        {
            options.Cookie.Name = "ReportForge.Session";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Strict;
            options.Cookie.SecurePolicy = Microsoft.AspNetCore.Http.CookieSecurePolicy.Always;
            // Fixed lifetime: an active session still ends after 8 hours, and a role removed at the provider stops working then.
            options.SlidingExpiration = false;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            // An API surface: answer 401/403 rather than redirecting to a login page.
            options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
            options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
            configure?.Invoke(options);
        });
        Registry.Add(ReportForgeSchemes.Cookie);
        return this;
    }

    /// <summary>Adds your own scheme under <paramref name="scheme"/>, and lets the default policies use it.</summary>
    public ReportForgeAuthenticationBuilder AddScheme<THandler, TOptions>(string scheme, Action<TOptions>? configure = null)
        where THandler : AuthenticationHandler<TOptions>
        where TOptions : AuthenticationSchemeOptions, new()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);
        Authentication.AddScheme<TOptions, THandler>(scheme, configure);
        Registry.Add(scheme);
        return this;
    }
}

/// <summary>The scheme names added through the builder, read when the policies are built.</summary>
internal sealed class ReportForgeSchemeRegistry
{
    private readonly List<string> _schemes = [];

    public IReadOnlyList<string> Schemes => _schemes;

    public void Add(string scheme)
    {
        if (!_schemes.Contains(scheme)) _schemes.Add(scheme);
    }
}
