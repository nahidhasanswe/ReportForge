using Microsoft.Extensions.Primitives;

namespace AspNet.Core.ReportForge.Discovery;

/// <summary>
/// Used with <see cref="TemplateReloadMode.OnDemand"/>: nothing is watched, and the file is compared with what
/// it was only when a cache asks.
/// </summary>
internal sealed class PolledFileChangeToken(string fullPath) : IChangeToken
{
    private readonly (DateTime, long) _initial = Stamp(fullPath);

    public bool HasChanged => Stamp(fullPath) != _initial;

    public bool ActiveChangeCallbacks => false;

    public IDisposable RegisterChangeCallback(Action<object?> callback, object? state) => Unused.Instance;

    private static (DateTime, long) Stamp(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? (file.LastWriteTimeUtc, file.Length) : (default, -1);
    }

    private sealed class Unused : IDisposable
    {
        public static readonly Unused Instance = new();
        public void Dispose() { }
    }
}
