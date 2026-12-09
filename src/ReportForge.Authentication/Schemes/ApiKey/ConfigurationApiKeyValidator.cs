using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Authentication;

/// <summary>One configured API key.</summary>
public sealed class ApiKeyEntry
{
    /// <summary>A stable, unique name for the key's owner. It becomes the user id.</summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// The key. With <see cref="ReportForgeAuthenticationOptions.HashApiKeys"/> on (the default) this is the SHA-256 hash as hex
    /// (see <see cref="ApiKeyHasher.Hash"/>); otherwise the key itself.
    /// </summary>
    public string Key { get; set; } = "";

    /// <summary>The tenant the key belongs to, or null for none.</summary>
    public string? Tenant { get; set; }

    /// <summary>The roles the key grants.</summary>
    public IList<string> Roles { get; set; } = [];
}

/// <summary>The keys <see cref="ConfigurationApiKeyValidator"/> accepts.</summary>
public sealed class ConfigurationApiKeyOptions
{
    /// <summary>The accepted keys.</summary>
    public IList<ApiKeyEntry> Keys { get; set; } = [];
}

/// <summary>
/// Validates keys against <see cref="ConfigurationApiKeyOptions.Keys"/>. Presented keys are hashed with SHA-256 and compared
/// in fixed time against every entry, so timing reveals neither which key matched nor how much of it was right.
/// </summary>
public sealed class ConfigurationApiKeyValidator(
    IOptionsMonitor<ConfigurationApiKeyOptions> keys,
    IOptionsMonitor<ReportForgeAuthenticationOptions> authentication,
    ILogger<ConfigurationApiKeyValidator> logger) : IApiKeyValidator
{
    /// <inheritdoc />
    public Task<ApiKeyValidationResult> ValidateAsync(string apiKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(apiKey);

        var hashed = authentication.CurrentValue.HashApiKeys;
        var presented = ApiKeyHasher.HashBytes(apiKey);
        ApiKeyEntry? match = null;

        // No early exit: every entry is compared, whether or not an earlier one matched.
        foreach (var entry in keys.CurrentValue.Keys)
        {
            var expected = Expected(entry, hashed);
            if (expected is not null && CryptographicOperations.FixedTimeEquals(presented, expected))
                match ??= entry;
        }

        return Task.FromResult(match is null
            ? ApiKeyValidationResult.Fail()
            : ApiKeyValidationResult.Success(match.Name, match.Tenant, match.Roles));
    }

    private byte[]? Expected(ApiKeyEntry entry, bool hashed)
    {
        if (string.IsNullOrEmpty(entry.Key) || string.IsNullOrWhiteSpace(entry.Name)) return null;
        if (!hashed) return ApiKeyHasher.HashBytes(entry.Key);

        try
        {
            var bytes = Convert.FromHexString(entry.Key.Trim());
            if (bytes.Length == SHA256.HashSizeInBytes) return bytes;
        }
        catch (FormatException)
        {
            // Falls through to the warning below.
        }

        // Only the owner's name is logged, never the key.
        logger.LogWarning("The API key configured for '{KeyName}' is not a SHA-256 hash in hex and is ignored.", entry.Name);
        return null;
    }
}
