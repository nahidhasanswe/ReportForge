using Microsoft.AspNetCore.Authentication;

namespace AspNet.Core.ReportForge.Authentication;

/// <summary>Settings for the basic authentication scheme.</summary>
public sealed class BasicAuthenticationOptions : AuthenticationSchemeOptions
{
    /// <summary>The realm named in the <c>WWW-Authenticate</c> challenge. Default <c>ReportForge</c>.</summary>
    public string Realm { get; set; } = "ReportForge";
}
