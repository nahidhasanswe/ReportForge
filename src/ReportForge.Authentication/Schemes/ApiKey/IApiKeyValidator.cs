namespace AspNet.Core.ReportForge.Authentication;

/// <summary>Checks an API key presented by a caller. Replace it to look keys up in a database or a vault.</summary>
public interface IApiKeyValidator
{
    /// <summary>Validates <paramref name="apiKey"/>. Never throw for an unknown key; return <see cref="ApiKeyValidationResult.Fail"/>.</summary>
    /// <param name="apiKey">The key exactly as the caller sent it. Never log it.</param>
    /// <param name="cancellationToken">Cancelled when the request is aborted.</param>
    Task<ApiKeyValidationResult> ValidateAsync(string apiKey, CancellationToken cancellationToken);
}

/// <summary>The outcome of <see cref="IApiKeyValidator.ValidateAsync"/>.</summary>
public sealed class ApiKeyValidationResult
{
    private ApiKeyValidationResult(bool isValid, string? name, string? tenant, IReadOnlyList<string> roles)
    {
        IsValid = isValid;
        Name = name;
        Tenant = tenant;
        Roles = roles;
    }

    /// <summary>Whether the key was accepted.</summary>
    public bool IsValid { get; }

    /// <summary>The stable name of the key's owner. It becomes the user id, so keep it unique and unchanging. Null on failure.</summary>
    public string? Name { get; }

    /// <summary>The tenant the key belongs to, or null for none.</summary>
    public string? Tenant { get; }

    /// <summary>The roles the key grants.</summary>
    public IReadOnlyList<string> Roles { get; }

    /// <summary>The key is not valid.</summary>
    public static ApiKeyValidationResult Fail() => new(false, null, null, []);

    /// <summary>The key is valid.</summary>
    /// <param name="name">A stable, unique name for the key's owner.</param>
    /// <param name="tenant">The tenant, or null.</param>
    /// <param name="roles">The roles granted, or null for none.</param>
    public static ApiKeyValidationResult Success(string name, string? tenant = null, IEnumerable<string>? roles = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new(true, name, string.IsNullOrWhiteSpace(tenant) ? null : tenant, [.. roles ?? []]);
    }
}
