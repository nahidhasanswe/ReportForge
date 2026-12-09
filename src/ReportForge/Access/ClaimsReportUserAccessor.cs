using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace AspNet.Core.ReportForge.Access;

/// <summary>
/// Default <see cref="IReportUserAccessor"/>: reads the current request's user. The user id is the first of
/// <c>NameIdentifier</c>, <c>sub</c> or <c>Name</c>, prefixed with the claim's issuer.
/// Replace it by registering your own <see cref="IReportUserAccessor"/> before ReportForge.
/// </summary>
internal sealed class ClaimsReportUserAccessor(IHttpContextAccessor http) : IReportUserAccessor
{
    private ClaimsPrincipal? User => http.HttpContext?.User is { Identity.IsAuthenticated: true } user ? user : null;

    public string? UserId =>
        User is { } user
        && (user.FindFirst(ClaimTypes.NameIdentifier) ?? user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.Name)) is { } claim
        && !string.IsNullOrEmpty(claim.Value)
            ? $"{claim.Issuer}\n{claim.Value}"
            : null;

    public string? Tenant => User?.FindFirst("tenant")?.Value is { Length: > 0 } tenant ? tenant : null;

    public IReadOnlyList<string> Roles =>
        User is { } user ? [.. user.FindAll(ClaimTypes.Role).Concat(user.FindAll("role")).Select(c => c.Value).Distinct()] : [];
}
