using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Authentication;

/// <summary>
/// <see cref="IReportUserAccessor"/> that reads the claim types set in <see cref="ReportForgeAuthenticationOptions.ClaimTypes"/>.
/// The user id is prefixed with the claim's issuer, so ids from different identity providers never collide.
/// </summary>
public sealed class ReportForgeClaimsUserAccessor(IHttpContextAccessor http, IOptions<ReportForgeAuthenticationOptions> options) : IReportUserAccessor
{
    private ClaimsPrincipal? User => http.HttpContext?.User is { Identity.IsAuthenticated: true } user ? user : null;

    /// <inheritdoc />
    public string? UserId =>
        User is { } user && First(user, options.Value.ClaimTypes.UserId) is { } claim ? $"{claim.Issuer}\n{claim.Value}" : null;

    /// <inheritdoc />
    public string? Tenant =>
        User is { } user && First(user, options.Value.ClaimTypes.Tenant) is { } claim ? claim.Value : null;

    /// <inheritdoc />
    public IReadOnlyList<string> Roles =>
        User is { } user
            ? [.. options.Value.ClaimTypes.Roles.SelectMany(type => user.FindAll(type)).Select(c => c.Value).Where(v => v.Length > 0).Distinct()]
            : [];

    private static Claim? First(ClaimsPrincipal user, IEnumerable<string> types) =>
        types.Select(user.FindFirst).FirstOrDefault(c => c is { Value.Length: > 0 });
}
