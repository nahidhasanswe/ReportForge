namespace AspNet.Core.ReportForge.Authentication;

/// <summary>Names of the authorization policies <c>UseDefaultPolicies</c> registers.</summary>
public static class ReportForgePolicies
{
    /// <summary>The studio: the session cookie only. Other methods sign in through the session exchange.</summary>
    public const string Studio = "ReportForge.Studio";

    /// <summary>The job queue: any registered scheme, authenticated user.</summary>
    public const string Queue = "ReportForge.Queue";

    /// <summary>The MCP endpoint: API key or bearer token, never a cookie.</summary>
    public const string Mcp = "ReportForge.Mcp";

    /// <summary>Studio editing and stored-procedure runs: needs the admin role.</summary>
    public const string Admin = "ReportForge.Admin";
}
