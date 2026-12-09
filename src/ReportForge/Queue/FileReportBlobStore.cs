using System.Collections.Concurrent;

namespace AspNet.Core.ReportForge.Queue;

/// <summary>PDFs as files that only the application's user can read.</summary>
internal sealed class FileReportBlobStore(string directory) : IReportBlobStore
{
    private const string Extension = ".pdf";
    private const string Partial = ".partial";

    // Files being written now. A slow report may not have touched its file for longer than the retention.
    private readonly ConcurrentDictionary<string, bool> _writing = new(StringComparer.Ordinal);

    public async Task<long> WriteAsync(
        string name, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken = default)
    {
        var path = PathOf(name);
        CreateDirectory();

        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous,
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        // Written beside the final name, so a half-written file is never offered for download.
        var temporary = path + Partial;
        _writing[Path.GetFileName(temporary)] = true;
        try
        {
            long length;
            await using (var file = new FileStream(temporary, options))
            {
                await write(file, cancellationToken);
                await file.FlushAsync(cancellationToken);
                length = file.Length;
            }
            File.Move(temporary, path, overwrite: true);
            return length;
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
        finally
        {
            _writing.TryRemove(Path.GetFileName(temporary), out _);
        }
    }

    public Task<Stream?> OpenReadAsync(string name, CancellationToken cancellationToken = default)
    {
        try
        {
            return Task.FromResult<Stream?>(new FileStream(PathOf(name), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, bufferSize: 64 * 1024, useAsync: true));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Task.FromResult<Stream?>(null);
        }
    }

    public Task<long?> GetLengthAsync(string name, CancellationToken cancellationToken = default)
    {
        // Files appear under their name only when complete: they are written beside it and moved.
        var file = new FileInfo(PathOf(name));
        return Task.FromResult<long?>(file.Exists ? file.Length : null);
    }

    public Task DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        var path = PathOf(name);
        if (Directory.Exists(directory)) File.Delete(path);
        return Task.CompletedTask;
    }

    public Task DeleteExpiredAsync(DateTimeOffset olderThan, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(directory)) return Task.CompletedTask;

        // Only files this class names: the folder may be one the application also uses for something else.
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles())
        {
            var name = file.Name.EndsWith(Partial, StringComparison.Ordinal) ? file.Name[..^Partial.Length] : file.Name;
            if (name.EndsWith(Extension, StringComparison.Ordinal) && IsName(name[..^Extension.Length])
                && file.LastWriteTimeUtc < olderThan.UtcDateTime && !_writing.ContainsKey(file.Name))
            {
                try { file.Delete(); }
                catch (IOException) { /* in use; the next pass gets it */ }
            }
        }
        return Task.CompletedTask;
    }

    // The same shape as a job id, so nothing else can be read, written or deleted.
    private static bool IsName(string name) => name.Length == 32 && name.All(char.IsAsciiHexDigitLower);

    private string PathOf(string name) => IsName(name)
        ? Path.Combine(directory, name + Extension)
        : throw new ArgumentException($"'{name}' is not a job id.", nameof(name));

    private void CreateDirectory()
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
