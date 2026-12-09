using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace AspNet.Core.ReportForge.Authentication;

/// <summary>
/// A fixed set of users, for development and small internal tools. Passwords are held as SHA-256 digests and compared
/// in constant time; an unknown user costs the same as a wrong password.
/// </summary>
public sealed class StaticBasicCredentialValidator : IBasicCredentialValidator
{
    private static readonly byte[] Unknown = SHA256.HashData("ReportForge.Unknown"u8);
    private readonly Dictionary<string, (byte[] Digest, string[] Roles)> _users = new(StringComparer.Ordinal);

    /// <summary>Adds a user. Returns this validator.</summary>
    /// <param name="userName">The user name. Compared case-sensitively.</param>
    /// <param name="password">The plain password. Only its digest is kept.</param>
    /// <param name="roles">Roles for the user's principal.</param>
    public StaticBasicCredentialValidator Add(string userName, string password, params string[] roles)
    {
        ArgumentException.ThrowIfNullOrEmpty(userName);
        ArgumentException.ThrowIfNullOrEmpty(password);
        _users[userName] = (SHA256.HashData(Encoding.UTF8.GetBytes(password)), roles ?? []);
        return this;
    }

    /// <inheritdoc />
    public ValueTask<ClaimsPrincipal?> ValidateAsync(string userName, string password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(userName);
        ArgumentNullException.ThrowIfNull(password);
        var known = _users.TryGetValue(userName, out var user);
        var supplied = SHA256.HashData(Encoding.UTF8.GetBytes(password));
        var equal = CryptographicOperations.FixedTimeEquals(supplied, known ? user.Digest : Unknown);
        if (!known || !equal) return ValueTask.FromResult<ClaimsPrincipal?>(null);

        var identity = new ClaimsIdentity(ReportForgeSchemes.Basic, ClaimTypes.Name, ClaimTypes.Role);
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, userName));
        identity.AddClaim(new Claim(ClaimTypes.Name, userName));
        foreach (var role in user.Roles) identity.AddClaim(new Claim(ClaimTypes.Role, role));
        return ValueTask.FromResult<ClaimsPrincipal?>(new ClaimsPrincipal(identity));
    }
}
