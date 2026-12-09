namespace AspNet.Core.ReportForge.Authentication;

/// <summary>Names of the authentication schemes ReportForge registers.</summary>
public static class ReportForgeSchemes
{
    /// <summary>API key in a request header.</summary>
    public const string ApiKey = "ReportForge.ApiKey";

    /// <summary>JWT bearer token.</summary>
    public const string Bearer = "ReportForge.Bearer";

    /// <summary>The studio session cookie.</summary>
    public const string Cookie = "ReportForge.Cookie";

    /// <summary>HTTP basic authentication.</summary>
    public const string Basic = "ReportForge.Basic";

    /// <summary>OpenID Connect challenge scheme (browser sign-in).</summary>
    public const string OpenIdConnect = "ReportForge.OpenIdConnect";

    /// <summary>Policy scheme that forwards each request to the matching scheme above.</summary>
    public const string Auto = "ReportForge.Auto";
}
