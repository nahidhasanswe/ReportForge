using System.Security.Claims;

namespace AspNet.Core.ReportForge.Authentication;

/// <summary>Checks the user name and password sent with HTTP basic authentication.</summary>
public interface IBasicCredentialValidator
{
    /// <summary>
    /// Validates the credentials. Compare secrets in constant time (<see cref="System.Security.Cryptography.CryptographicOperations.FixedTimeEquals"/>).
    /// </summary>
    /// <param name="userName">The user name from the header.</param>
    /// <param name="password">The password from the header. Never log it.</param>
    /// <param name="cancellationToken">Cancelled when the request is aborted.</param>
    /// <returns>The signed-in user, or <see langword="null"/> when the credentials are wrong.</returns>
    ValueTask<ClaimsPrincipal?> ValidateAsync(string userName, string password, CancellationToken cancellationToken);
}
