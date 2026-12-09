using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Authentication;

/// <summary>Registers the <see cref="ReportForgePolicies"/>.</summary>
public static class ReportForgePolicyExtensions
{
    /// <summary>
    /// Registers the four ReportForge policies. They use the schemes added through the builder, read when the first
    /// request is authorized, so the order of <c>Add*</c> calls does not matter.
    /// </summary>
    public static ReportForgeAuthenticationBuilder UseDefaultPolicies(this ReportForgeAuthenticationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.EnsureAutoScheme();
        builder.Services.AddSingleton<IConfigureOptions<AuthorizationOptions>>(sp =>
            new ConfigureOptions<AuthorizationOptions>(authorization =>
                Configure(authorization, builder.Registry.Schemes, sp.GetRequiredService<IOptions<ReportForgeAuthenticationOptions>>().Value)));
        return builder;
    }

    private static void Configure(AuthorizationOptions authorization, IReadOnlyList<string> registered, ReportForgeAuthenticationOptions options)
    {
        string[] Schemes(ReportForgeSurface surface, params string[] defaults)
        {
            var chosen = options.AllowedSchemesPerSurface.TryGetValue(surface, out var custom) ? custom : defaults;
            return [.. chosen.Where(registered.Contains)];
        }

        void Add(string name, string[] schemes, Action<AuthorizationPolicyBuilder>? more = null)
        {
            // No scheme means nobody can sign in. Fail closed rather than fall back to the host's default scheme.
            var policy = new AuthorizationPolicyBuilder(schemes.Length > 0 ? schemes : [ReportForgeSchemes.Auto]).RequireAuthenticatedUser();
            more?.Invoke(policy);
            // Auto may forward to a scheme this surface does not allow (for example the cookie on Mcp), so it only
            // supplies the challenge here. The assertion makes sure nobody passes.
            if (schemes.Length == 0) policy.RequireAssertion(_ => false);
            authorization.AddPolicy(name, policy.Build());
        }

        Add(ReportForgePolicies.Studio, Schemes(ReportForgeSurface.Studio, ReportForgeSchemes.Cookie));
        Add(ReportForgePolicies.Queue, Schemes(ReportForgeSurface.Queue, [.. registered]));
        Add(ReportForgePolicies.Mcp, Schemes(ReportForgeSurface.Mcp, ReportForgeSchemes.ApiKey, ReportForgeSchemes.Bearer));
        Add(ReportForgePolicies.Admin, Schemes(ReportForgeSurface.Studio, ReportForgeSchemes.Cookie),
            policy => policy.RequireAssertion(context =>
                options.ClaimTypes.Roles.Any(type => context.User.HasClaim(type, options.AdminRole))));
    }
}
