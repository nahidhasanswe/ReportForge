using System.Security.Cryptography;
using System.Text;

namespace AspNet.Core.ReportForge.Authentication;

/// <summary>Hashes API keys for storage in configuration.</summary>
public static class ApiKeyHasher
{
    /// <summary>Returns the SHA-256 hash of <paramref name="apiKey"/> as lowercase hex, the form <see cref="ApiKeyEntry.Key"/> expects when hashing is on.</summary>
    public static string Hash(string apiKey)
    {
        ArgumentNullException.ThrowIfNull(apiKey);
        return Convert.ToHexStringLower(HashBytes(apiKey));
    }

    internal static byte[] HashBytes(string apiKey) => SHA256.HashData(Encoding.UTF8.GetBytes(apiKey));
}
