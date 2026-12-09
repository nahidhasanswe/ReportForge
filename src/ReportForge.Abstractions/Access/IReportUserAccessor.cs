namespace AspNet.Core.ReportForge;

/// <summary>
/// The signed-in user of the current request, as ReportForge surfaces (queue, studio, MCP) see them.
/// The values come from the authenticated principal, never from the client's request.
/// </summary>
public interface IReportUserAccessor
{
    /// <summary>
    /// A stable identifier of the user, qualified by who issued it, or null when nobody is signed in.
    /// </summary>
    string? UserId { get; }

    /// <summary>The user's tenant, or null when there is none.</summary>
    string? Tenant { get; }

    /// <summary>The user's roles; empty when nobody is signed in.</summary>
    IReadOnlyList<string> Roles { get; }
}
