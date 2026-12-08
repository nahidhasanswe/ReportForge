using System.Security.Cryptography;
using System.Text;
using ReportForge.Discovery;
using ReportForge.Security;

namespace ReportForge.Preview;

/// <summary>A file's text and the stamp a later save must quote.</summary>
internal sealed record StudioFile(string Path, string Content, string Version);

/// <summary>Why a file operation was refused.</summary>
internal sealed class StudioFileException(int status, string message, string? currentVersion = null) : Exception(message)
{
    public int Status { get; } = status;
    public string? CurrentVersion { get; } = currentVersion;
}

/// <summary>
/// Reads and writes the files the studio may touch. Saving keeps the file's byte order mark and line
/// endings, never overwrites a change it has not seen, and replaces the file in one step.
/// </summary>
internal sealed class StudioFileService(ReportPathResolver paths)
{
    private const int MaxBytes = 1024 * 1024;
    private static readonly string[] EditableExtensions = [".cshtml", ".css"];
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];
    private static readonly char[] ForbiddenCharacters = ['<', '>', ':', '"', '|', '?', '*'];

    private readonly SemaphoreSlim _writes = new(1, 1);

    public IReadOnlyList<string> List() => ReportDirectory.Scan(paths.Root).Keys
        .Where(path => HasEditableExtension(path) && IsAllowed(path))
        .Order(StringComparer.Ordinal)
        .ToList();

    public async Task<StudioFile> ReadAsync(string path, CancellationToken cancellationToken)
    {
        var (relative, full) = Locate(path);
        if (!File.Exists(full)) throw new StudioFileException(404, $"'{relative}' does not exist.");
        if (new FileInfo(full).Length > MaxBytes) throw new StudioFileException(422, $"'{relative}' is too large to edit here.");

        var bytes = await File.ReadAllBytesAsync(full, cancellationToken);
        try
        {
            var start = bytes.AsSpan().StartsWith(Bom) ? Bom.Length : 0;
            return new StudioFile(relative, StrictUtf8.GetString(bytes, start, bytes.Length - start), VersionOf(bytes));
        }
        catch (DecoderFallbackException)
        {
            // Saving would silently corrupt it.
            throw new StudioFileException(422, $"'{relative}' is not UTF-8 text.");
        }
    }

    /// <param name="path">File relative to the reports directory.</param>
    /// <param name="content">New text.</param>
    /// <param name="expectedVersion">Stamp from when the file was read; null if it should not exist yet.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    public Task<StudioFile> SaveAsync(string path, string content, string? expectedVersion, CancellationToken cancellationToken)
    {
        var (relative, full) = Locate(path);
        return WriteAsync(relative, full, content, expectedVersion, checkVersion: true, cancellationToken);
    }

    /// <summary>Creates a file with starter content. Fails if it exists.</summary>
    public Task<StudioFile> CreateAsync(string path, CancellationToken cancellationToken)
    {
        var (relative, full) = Locate(path);
        if (File.Exists(full) || Directory.Exists(full)) throw new StudioFileException(409, $"'{relative}' already exists.");
        return WriteAsync(relative, full, Starter(relative), expectedVersion: null, checkVersion: true, cancellationToken);
    }

    /// <summary>Writes a sample data file, which the studio always overwrites.</summary>
    public Task<StudioFile> SaveSampleAsync(string path, string content, CancellationToken cancellationToken)
    {
        var (relative, full) = Locate(path, ".sample.json");
        // A component report may have no folder in the reports directory yet.
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        return WriteAsync(relative, full, content, expectedVersion: null, checkVersion: false, cancellationToken);
    }

    private async Task<StudioFile> WriteAsync(string relative, string full, string content, string? expectedVersion,
        bool checkVersion, CancellationToken cancellationToken)
    {
        if (Encoding.UTF8.GetByteCount(content) > MaxBytes) throw new StudioFileException(422, "The file is too large.");

        await _writes.WaitAsync(cancellationToken);
        var temporary = $"{full}.{Guid.NewGuid():N}.tmp";
        try
        {
            var existing = File.Exists(full) ? await File.ReadAllBytesAsync(full, cancellationToken) : null;
            var current = existing is null ? null : VersionOf(existing);
            if (checkVersion && current != expectedVersion)
                throw new StudioFileException(409, current is null
                    ? $"'{relative}' was deleted on disk."
                    : $"'{relative}' changed on disk.", current);

            var bytes = Encode(content, existing);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
            if (existing is not null && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(full));
            File.Move(temporary, full, overwrite: true);
            return new StudioFile(relative, content, VersionOf(bytes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StudioFileException(422, $"'{relative}' could not be written: {ex.GetType().Name}.");
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            _writes.Release();
        }
    }

    private static byte[] Encode(string content, byte[]? existing)
    {
        var firstNewLine = existing is null ? -1 : Array.IndexOf(existing, (byte)'\n');
        if (firstNewLine >= 0)
            content = content.ReplaceLineEndings(firstNewLine > 0 && existing![firstNewLine - 1] == '\r' ? "\r\n" : "\n");

        var bytes = Encoding.UTF8.GetBytes(content);
        return existing is not null && existing.AsSpan().StartsWith(Bom) ? [.. Bom, .. bytes] : bytes;
    }

    private static string VersionOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static bool HasEditableExtension(string path) =>
        EditableExtensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private (string Relative, string Full) Locate(string path, string? suffix = null)
    {
        string relative;
        try
        {
            relative = paths.Resolve(path);
        }
        catch (ReportPathException ex)
        {
            throw new StudioFileException(422, ex.Message);
        }

        var allowedType = suffix is null ? HasEditableExtension(relative) : relative.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
        if (!allowedType)
            throw new StudioFileException(422, $"Only {suffix ?? string.Join(" and ", EditableExtensions)} files can be edited.");
        if (!IsAllowed(relative))
            throw new StudioFileException(422, $"'{path}' is hidden, linked or has a name that is not allowed.");

        return (relative, System.IO.Path.Combine(paths.Root, relative));
    }

    // No hidden entries, no links anywhere along the way, and names that work on every platform.
    private bool IsAllowed(string relative)
    {
        var current = paths.Root;
        foreach (var part in relative.Split('/'))
        {
            if (part.StartsWith('.') || part.EndsWith('.') || part.EndsWith(' ') || part.StartsWith(' ')
                || part.IndexOfAny(ForbiddenCharacters) >= 0 || part.Any(char.IsControl))
                return false;
            current = System.IO.Path.Combine(current, part);
            if (new FileInfo(current).LinkTarget is not null) return false;
        }
        return true;
    }

    private static string Starter(string path) => path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)
        ? "/* Styles */\n"
        : """
          <!DOCTYPE html>
          <html>
          <head>
            <meta charset="utf-8">
            <style>
              @@page { size: A4; margin: 15mm; }
              body { font-family: Helvetica, Arial, sans-serif; }
            </style>
          </head>
          <body>
            <h1>New report</h1>
          </body>
          </html>

          """.ReplaceLineEndings("\n");
}
