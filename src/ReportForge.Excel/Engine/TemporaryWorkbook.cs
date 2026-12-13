namespace AspNet.Core.ReportForge.Excel;

/// <summary>A scratch file for a workbook that is too big to keep in memory: readable by this user only, gone when disposed.</summary>
internal sealed class TemporaryWorkbook : IAsyncDisposable
{
    private TemporaryWorkbook(FileStream stream) => Stream = stream;

    public FileStream Stream { get; }

    public static TemporaryWorkbook Create()
    {
        var path = Path.Combine(Path.GetTempPath(), "reportforge-" + Guid.NewGuid().ToString("N") + ".xlsx.tmp");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None, BufferSize = 64 * 1024,
            Options = FileOptions.DeleteOnClose | FileOptions.Asynchronous,
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new TemporaryWorkbook(new FileStream(path, options));
    }

    public ValueTask DisposeAsync() => Stream.DisposeAsync();
}
