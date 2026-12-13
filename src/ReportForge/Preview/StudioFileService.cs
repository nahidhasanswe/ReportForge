using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using AspNet.Core.ReportForge.Discovery;
using AspNet.Core.ReportForge.Rendering;
using AspNet.Core.ReportForge.Security;

namespace AspNet.Core.ReportForge.Preview;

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
internal sealed class StudioFileService(
    ReportPathResolver paths, IOptions<ReportForgeOptions> options, IHostEnvironment environment, ComponentReports components)
{
    /// <summary>
    /// Marks a component source file. A report path cannot start with <c>~</c>, so the two never collide.
    /// </summary>
    public const string ComponentPrefix = "~components/";

    private const int MaxBytes = 1024 * 1024;
    private static readonly string[] EditableExtensions = [".cshtml", ".css"];
    private static readonly string[] ComponentExtensions = [".razor"];
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];
    // Windows cannot create or open these, with any extension.
    private static readonly System.Text.RegularExpressions.Regex ReservedName = new(
        @"^(CON|PRN|AUX|NUL|COM[1-9\u00B9\u00B2\u00B3]|LPT[1-9\u00B9\u00B2\u00B3])$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly char[] ForbiddenCharacters = ['<', '>', ':', '"', '|', '?', '*'];

    private readonly SemaphoreSlim _writes = new(1, 1);

    // Looked up each time: the folder may be created while the application runs.
    private ReportPathResolver? Components =>
        options.Value.StudioComponentsDirectory is { Length: > 0 } folder
        && Path.GetFullPath(folder, environment.ContentRootPath) is var full && Directory.Exists(full)
            ? new ReportPathResolver(full)
            : null;

    public IReadOnlyList<string> List()
    {
        var files = ReportDirectory.Scan(paths.Root).Keys
            .Where(path => HasExtension(path, EditableExtensions) && IsAllowed(paths.Root, path));
        if (Components is { } source)
        {
            files = files.Concat(ReportDirectory.Scan(source.Root).Keys
                .Where(path => HasExtension(path, ComponentExtensions) && !IsBuildOutput(path) && IsAllowed(source.Root, path))
                .Select(path => ComponentPrefix + path));
        }
        return files.Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// For each component report, its source file: the one named after the component. Reports whose component has
    /// no such file, or more than one, are left out.
    /// </summary>
    public IReadOnlyDictionary<string, string> ComponentSources()
    {
        var sources = List().Where(path => path.StartsWith(ComponentPrefix, StringComparison.Ordinal))
            .ToLookup(path => Path.GetFileNameWithoutExtension(path), StringComparer.Ordinal);
        return components.All
            .Select(report => (Report: report.Key, Files: sources[report.Value.Name].ToList()))
            .Where(match => match.Files.Count == 1)
            .ToDictionary(match => match.Report, match => match.Files[0], StringComparer.Ordinal);
    }

    public async Task<StudioFile> ReadAsync(string path, CancellationToken cancellationToken)
    {
        var (relative, full) = Locate(path);
        if (!File.Exists(full)) throw new StudioFileException(404, $"'{relative}' does not exist.");
        if (new FileInfo(full).Length > MaxBytes) throw new StudioFileException(422, $"'{relative}' is too large to edit here.");

        var bytes = await File.ReadAllBytesAsync(full, cancellationToken);
        try
        {
            return new StudioFile(relative, Decode(bytes), VersionOf(bytes));
        }
        catch (DecoderFallbackException)
        {
            // Saving would silently corrupt it.
            throw new StudioFileException(422, $"'{relative}' is not UTF-8 text.");
        }
    }

    /// <summary>The text of a UTF-8 file, without its byte order mark.</summary>
    /// <exception cref="DecoderFallbackException">It is not UTF-8.</exception>
    internal static string Decode(byte[] bytes)
    {
        var start = bytes.AsSpan().StartsWith(Bom) ? Bom.Length : 0;
        return StrictUtf8.GetString(bytes, start, bytes.Length - start);
    }

    /// <summary>
    /// The text of a sample file. UTF-16, which some Windows tools write, is read too; saving makes it UTF-8.
    /// </summary>
    /// <exception cref="DecoderFallbackException">It is neither.</exception>
    internal static string DecodeSample(byte[] bytes)
    {
        var bigEndian = bytes is [0xFE, 0xFF, ..];
        var littleEndian = bytes is [0xFF, 0xFE, ..] and not [0xFF, 0xFE, 0, 0, ..]; // the latter is UTF-32
        if (!bigEndian && !littleEndian) return Decode(bytes);
        return new UnicodeEncoding(bigEndian, byteOrderMark: false, throwOnInvalidBytes: true).GetString(bytes, 2, bytes.Length - 2);
    }

    /// <param name="path">File relative to the reports directory.</param>
    /// <param name="content">New text.</param>
    /// <param name="expectedVersion">Stamp from when the file was read; null if it should not exist yet.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    public Task<StudioFile> SaveAsync(string path, string content, string? expectedVersion, CancellationToken cancellationToken)
    {
        var (relative, full) = Locate(path);
        return WriteAsync(relative, full, content, expectedVersion, cancellationToken);
    }

    /// <summary>Creates a file with starter content. Fails if it exists.</summary>
    public Task<StudioFile> CreateAsync(string path, CancellationToken cancellationToken)
    {
        var (relative, full) = Locate(path);
        if (File.Exists(full) || Directory.Exists(full)) throw new StudioFileException(409, $"'{relative}' already exists.");
        return WriteAsync(relative, full, Starter(relative), expectedVersion: null, cancellationToken);
    }

    /// <summary>
    /// Writes an uploaded <c>.xlsx</c> template. Only <c>.xlsx</c> paths are accepted, and this is the only way the studio writes one:
    /// the text editor never sees them. <paramref name="validate"/> runs after the version check and before anything is written, so a
    /// file it refuses leaves the disk as it was. As with <see cref="SaveAsync"/>, an existing file is replaced only when
    /// <paramref name="expectedVersion"/> is the version that was seen; a new file must not exist yet.
    /// </summary>
    /// <param name="path">File relative to the reports directory.</param>
    /// <param name="bytes">The workbook.</param>
    /// <param name="expectedVersion">Stamp of the file being replaced; null for a new file.</param>
    /// <param name="validate">Throws to refuse the content.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    public async Task<StudioFile> SaveTemplateAsync(string path, byte[] bytes, string? expectedVersion,
        Func<byte[], CancellationToken, Task> validate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(validate);
        var (relative, full) = Locate(path, ".xlsx");
        if (Directory.Exists(full)) throw new StudioFileException(409, $"'{relative}' is a folder.");

        await _writes.WaitAsync(cancellationToken);
        var temporary = $"{full}.{Guid.NewGuid():N}.tmp";
        try
        {
            var existing = File.Exists(full) ? await File.ReadAllBytesAsync(full, cancellationToken) : null;
            var current = existing is null ? null : VersionOf(existing);
            if (expectedVersion is null && current is not null) throw new StudioFileException(409, $"'{relative}' already exists.", current);
            if (current != expectedVersion)
                throw new StudioFileException(409, current is null ? $"'{relative}' was deleted on disk." : $"'{relative}' changed on disk.", current);

            await validate(bytes, cancellationToken);

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
            if (existing is not null && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(full));
            File.Move(temporary, full, overwrite: true);
            return new StudioFile(relative, "", VersionOf(bytes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StudioFileException(422, $"'{relative}' could not be written: {ex.GetType().Name}.");
        }
        finally
        {
            try
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A scanner may be holding it. A leftover file is better than no more saving.
            }
            finally
            {
                _writes.Release();
            }
        }
    }

    /// <summary>Writes a sample data file. As <see cref="SaveAsync"/>, it overwrites only the version it was given.</summary>
    public Task<StudioFile> SaveSampleAsync(string path, string content, string? expectedVersion, CancellationToken cancellationToken)
    {
        var (relative, full) = Locate(path, ".sample.json");
        // WriteAsync creates a missing folder, but only once the checks have passed.
        return WriteAsync(relative, full, content, expectedVersion, cancellationToken);
    }

    private async Task<StudioFile> WriteAsync(string relative, string full, string content, string? expectedVersion,
        CancellationToken cancellationToken)
    {
        if (Encoding.UTF8.GetByteCount(content) > MaxBytes) throw new StudioFileException(422, "The file is too large.");

        await _writes.WaitAsync(cancellationToken);
        var temporary = $"{full}.{Guid.NewGuid():N}.tmp";
        try
        {
            var existing = File.Exists(full) ? await File.ReadAllBytesAsync(full, cancellationToken) : null;
            var current = existing is null ? null : VersionOf(existing);
            if (current != expectedVersion)
                throw new StudioFileException(409, current is null
                    ? $"'{relative}' was deleted on disk."
                    : $"'{relative}' changed on disk.", current);

            // UTF-32 starts like UTF-16 and cannot be read as either; saving would destroy it.
            if (existing is [0xFF, 0xFE, 0, 0, ..])
                throw new StudioFileException(422, $"'{relative}' is not UTF-8 text.");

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
            try
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A scanner may be holding it. A leftover file is better than no more saving.
            }
            finally
            {
                _writes.Release();
            }
        }
    }

    private static byte[] Encode(string content, byte[]? existing)
    {
        // The existing text, read as it is stored, tells which line ending to keep.
        var old = existing is not null && IsUtf16(existing) ? Utf16Text(existing) : null;
        var firstNewLine = old is not null ? old.IndexOf('\n') : existing is null ? -1 : Array.IndexOf(existing, (byte)'\n');
        if (firstNewLine >= 0)
        {
            // Only the two usual endings: other separator characters are part of the text.
            content = content.Replace("\r\n", "\n");
            var crlf = old is not null ? firstNewLine > 0 && old[firstNewLine - 1] == '\r'
                : firstNewLine > 0 && existing![firstNewLine - 1] == '\r';
            if (crlf) content = content.Replace("\n", "\r\n");
        }

        var bytes = Encoding.UTF8.GetBytes(content);
        return existing is not null && existing.AsSpan().StartsWith(Bom) ? [.. Bom, .. bytes] : bytes;
    }

    private static bool IsUtf16(byte[] bytes) =>
        bytes is [0xFE, 0xFF, ..] || (bytes is [0xFF, 0xFE, ..] and not [0xFF, 0xFE, 0, 0, ..]);

    private static string? Utf16Text(byte[] bytes)
    {
        try { return DecodeSample(bytes); }
        catch (DecoderFallbackException) { return null; }
    }

    internal static string VersionOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static bool HasExtension(string path, string[] extensions) =>
        extensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private static bool IsBuildOutput(string path) => path.Split('/')[..^1]
        .Any(part => part.Equals("bin", StringComparison.OrdinalIgnoreCase) || part.Equals("obj", StringComparison.OrdinalIgnoreCase));

    // Relative is the name the studio uses; Full is the file.
    private (string Relative, string Full) Locate(string path, string? suffix = null)
    {
        var root = paths;
        var prefix = "";
        var extensions = EditableExtensions;
        if (suffix is null && path.StartsWith(ComponentPrefix, StringComparison.Ordinal))
        {
            root = Components ?? throw new StudioFileException(422, "Editing component source is not set up.");
            (path, prefix, extensions) = (path[ComponentPrefix.Length..], ComponentPrefix, ComponentExtensions);
        }

        // Checked on what was asked for: Windows drops a trailing dot or space when it resolves a path ("Sales./R.xlsx" is "Sales/R.xlsx").
        if (path.Replace('\\', '/').Split('/').Any(part => part is not ("." or "..") && (part.EndsWith('.') || part.EndsWith(' '))))
            throw new StudioFileException(422, $"'{path}' is hidden, linked or has a name that is not allowed.");

        string relative;
        try
        {
            relative = root.Resolve(path);
        }
        catch (ReportPathException ex)
        {
            throw new StudioFileException(422, ex.Message);
        }

        var allowedType = suffix is null ? HasExtension(relative, extensions) : relative.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
        if (!allowedType)
            throw new StudioFileException(422, $"Only {suffix ?? string.Join(" and ", extensions)} files can be edited.");
        if (!IsAllowed(root.Root, relative) || (prefix.Length > 0 && IsBuildOutput(relative)))
            throw new StudioFileException(422, $"'{path}' is hidden, linked or has a name that is not allowed.");

        return (prefix + relative, System.IO.Path.Combine(root.Root, relative));
    }

    // No hidden entries, no links anywhere along the way, and names that work on every platform.
    private static bool IsAllowed(string root, string relative)
    {
        var current = root;
        foreach (var part in relative.Split('/'))
        {
            if (part.StartsWith('.') || part.EndsWith('.') || part.EndsWith(' ') || part.StartsWith(' ')
                || part.IndexOfAny(ForbiddenCharacters) >= 0 || part.Any(char.IsControl))
                return false;
            if (ReservedName.IsMatch(part.Split('.')[0].TrimEnd(' '))) return false;
            current = System.IO.Path.Combine(current, part);
            if (new FileInfo(current).LinkTarget is not null) return false;
        }
        return true;
    }

    private static string Starter(string path) => path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)
        ? "/* Styles */\n"
        : path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase)
        ? "<h1>New component</h1>\n\n@code {\n}\n"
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
