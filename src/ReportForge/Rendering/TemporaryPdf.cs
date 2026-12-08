namespace AspNet.Core.ReportForge.Rendering;

internal static class TemporaryPdf
{
    /// <summary>A new file, deleted when closed.</summary>
    public static FileStream Create()
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose,
        };
        // Reports may hold private data: only this user may read the file.
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(Path.Combine(Path.GetTempPath(), $"reportforge-{Guid.NewGuid():N}.pdf"), options);
    }
}
