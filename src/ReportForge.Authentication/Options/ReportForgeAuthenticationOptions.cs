using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Authentication;

/// <summary>The parts of ReportForge that authentication protects.</summary>
public enum ReportForgeSurface
{
    /// <summary>The studio and its API.</summary>
    Studio,

    /// <summary>The report job queue endpoints.</summary>
    Queue,

    /// <summary>The MCP endpoint.</summary>
    Mcp,
}

/// <summary>Settings for ReportForge authentication.</summary>
public sealed class ReportForgeAuthenticationOptions
{
    /// <summary>Which claims hold the user id, tenant and roles. Each list is tried in order.</summary>
    public ReportForgeClaimTypes ClaimTypes { get; } = new();

    /// <summary>The request header that carries an API key. Default <c>X-Api-Key</c>.</summary>
    public string ApiKeyHeader { get; set; } = "X-Api-Key";

    /// <summary>Accept the API key in the query string too. Off by default: URLs end up in logs.</summary>
    public bool AllowApiKeyInQueryString { get; set; }

    /// <summary>Configured API keys are SHA-256 hashes, not plain text. On by default.</summary>
    public bool HashApiKeys { get; set; } = true;

    /// <summary>Allow basic authentication over plain HTTP. For local development only.</summary>
    public bool AllowInsecureBasicAuth { get; set; }

    /// <summary>The role the <c>ReportForge.Admin</c> policy requires. Default <c>ReportAdmin</c>.</summary>
    public string AdminRole { get; set; } = "ReportAdmin";

    /// <summary>
    /// Overrides which schemes a surface accepts. A surface that is not listed uses the defaults:
    /// studio = cookie; queue = every registered scheme; MCP = API key and bearer.
    /// </summary>
    public IDictionary<ReportForgeSurface, IList<string>> AllowedSchemesPerSurface { get; } =
        new Dictionary<ReportForgeSurface, IList<string>>();

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(ApiKeyHeader))
            throw new OptionsValidationException(nameof(ReportForgeAuthenticationOptions), typeof(ReportForgeAuthenticationOptions),
                [$"{nameof(ApiKeyHeader)} must not be empty."]);
        if (string.IsNullOrWhiteSpace(AdminRole))
            throw new OptionsValidationException(nameof(ReportForgeAuthenticationOptions), typeof(ReportForgeAuthenticationOptions),
                [$"{nameof(AdminRole)} must not be empty."]);
        if (ClaimTypes.UserId.Count == 0 || ClaimTypes.Roles.Count == 0)
            throw new OptionsValidationException(nameof(ReportForgeAuthenticationOptions), typeof(ReportForgeAuthenticationOptions),
                [$"{nameof(ClaimTypes)}.{nameof(ReportForgeClaimTypes.UserId)} and .{nameof(ReportForgeClaimTypes.Roles)} need at least one claim type."]);
    }
}

/// <summary>Claim types read for the signed-in user. Each list is tried in order; the first claim found wins.</summary>
public sealed class ReportForgeClaimTypes
{
    /// <summary>User id claims. Default: name identifier, <c>sub</c>, name.</summary>
    public IList<string> UserId { get; } = [System.Security.Claims.ClaimTypes.NameIdentifier, "sub", System.Security.Claims.ClaimTypes.Name];

    /// <summary>Tenant claims. Default: <c>tenant</c>.</summary>
    public IList<string> Tenant { get; } = ["tenant"];

    /// <summary>Role claims. Every claim of every listed type counts. Default: role, <c>role</c>, <c>roles</c>.</summary>
    public IList<string> Roles { get; } = [System.Security.Claims.ClaimTypes.Role, "role", "roles"];
}
