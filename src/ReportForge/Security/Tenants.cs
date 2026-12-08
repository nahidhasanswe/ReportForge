using System.Text.RegularExpressions;

namespace AspNet.Core.ReportForge.Security;

/// <summary>The <c>_Tenants/{key}/</c> overlay: one rule for templates and assets.</summary>
internal static partial class Tenants
{
    public const string Folder = "_Tenants";

    /// <summary>Returns the key, or null for none. Anything that could name another folder is refused.</summary>
    public static string? Validate(string? tenant) =>
        string.IsNullOrEmpty(tenant) ? null
        : Key().IsMatch(tenant) ? tenant
        : throw new ReportPathException($"'{tenant}' is not a valid tenant key. Use letters, digits, '-' and '_'.");

    public static bool IsKey(string name) => Key().IsMatch(name);

    /// <summary>Whether a normalised relative path lies in the tenant folder (any letter case).</summary>
    public static bool Contains(string relativePath) =>
        relativePath.Equals(Folder, StringComparison.OrdinalIgnoreCase) ||
        relativePath.StartsWith(Folder + "/", StringComparison.OrdinalIgnoreCase);

    public static string PathFor(string tenant, string relativePath) => $"{Folder}/{tenant}/{relativePath}";

    // \z, not $: $ would accept a trailing newline.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z")]
    private static partial Regex Key();
}
