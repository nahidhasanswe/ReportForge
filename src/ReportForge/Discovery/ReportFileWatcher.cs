using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using AspNet.Core.ReportForge.Security;

namespace AspNet.Core.ReportForge.Discovery;

/// <summary>
/// The single source of "files changed". Operating system events (or a timer) only trigger a rescan;
/// what changed comes from comparing snapshots, so editor temp files, rename-based saves, folder moves
/// and lost events need no special cases. Compiled templates are invalidated before subscribers are told.
/// </summary>
internal sealed class ReportFileWatcher(
    ReportPathResolver paths, IOptions<ReportForgeOptions> options, ILogger<ReportFileWatcher> logger) : IDisposable
{
    private static readonly TimeSpan MaxDebounce = TimeSpan.FromSeconds(2);

    private readonly ReportForgeOptions _options = options.Value;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, CancellationTokenSource> _tokens = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Channel<ReportChangeSet>> _subscribers = [];
    private readonly CancellationTokenSource _stopping = new();
    private readonly SemaphoreSlim _signal = new(0);
    private FileSystemWatcher? _native;
    private bool _started;
    private bool _disposed;

    /// <summary>A token that fires when the file is added, changed or removed.</summary>
    public IChangeToken Watch(string relativePath)
    {
        var key = relativePath.TrimStart('/');
        lock (_lock)
        {
            if (_disposed) return NullChangeToken.Singleton;
            Start();
            if (!_tokens.TryGetValue(key, out var source)) _tokens[key] = source = new CancellationTokenSource();
            return new CancellationChangeToken(source.Token);
        }
    }

    public async IAsyncEnumerable<ReportChangeSet> SubscribeAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var channel = Channel.CreateUnbounded<ReportChangeSet>();
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Start();
            _subscribers.Add(channel);
        }

        try
        {
            await foreach (var change in channel.Reader.ReadAllAsync(cancellationToken))
                yield return change;
        }
        finally
        {
            lock (_lock) _subscribers.Remove(channel);
        }
    }

    // Called with the lock held.
    private void Start()
    {
        if (_started) return;
        if (!Directory.Exists(paths.Root))
            throw new DirectoryNotFoundException($"ReportForge reports directory '{paths.Root}' does not exist.");

        var polling = _options.UsePollingWatcher || !TryStartNative();
        var baseline = Scan();
        var stopping = _stopping.Token;
        _ = Task.Run(() => RunAsync(baseline, polling, stopping), CancellationToken.None);
        _started = true;
    }

    // Reports in a linked folder can be rendered if it leads to somewhere inside, so changes there matter too.
    private Dictionary<string, FileStamp> Scan() => ReportDirectory.Scan(paths.Root, IsInside, logger);

    private bool IsInside(string folder)
    {
        try
        {
            paths.Resolve(folder);
            return true;
        }
        catch (ReportPathException)
        {
            return false;
        }
    }

    private bool TryStartNative()
    {
        try
        {
            _native = new FileSystemWatcher(paths.Root)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                               NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            _native.Created += (_, _) => Signal();
            _native.Changed += (_, _) => Signal();
            _native.Deleted += (_, _) => Signal();
            _native.Renamed += (_, _) => Signal();
            _native.Error += (_, e) =>
            {
                // Typically a full event buffer. A rescan recovers whatever was missed.
                logger.LogWarning(e.GetException(), "Report watcher reported an error; rescanning.");
                Signal();
            };
            _native.EnableRaisingEvents = true;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            logger.LogWarning(ex, "File system events are unavailable; polling the reports directory instead.");
            _native?.Dispose();
            _native = null;
            return false;
        }
    }

    // An event can arrive while the watcher is being disposed.
    private void Signal()
    {
        try
        {
            _signal.Release();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task RunAsync(Dictionary<string, FileStamp> snapshot, bool polling, CancellationToken stopping)
    {
        // Events can be missed while the operating system is still setting the watch up.
        var wait = polling ? _options.PollingInterval : TimeSpan.FromSeconds(1);
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                if (polling)
                {
                    await Task.Delay(wait, stopping);
                }
                else
                {
                    if (await _signal.WaitAsync(wait, stopping)) await DebounceAsync(stopping);
                    wait = Timeout.InfiniteTimeSpan;
                }

                var current = Scan();
                var change = Compare(snapshot, current);
                snapshot = current;
                if (change is not null) Publish(change);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException
                                       && stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Report watcher failed to process a change.");
            }
        }
    }

    /// <summary>Waits for a quiet period, but not forever while something keeps writing.</summary>
    private async Task DebounceAsync(CancellationToken stopping)
    {
        var started = TimeProvider.System.GetTimestamp();
        while (await _signal.WaitAsync(_options.WatcherDebounce, stopping))
            if (TimeProvider.System.GetElapsedTime(started) > MaxDebounce) break;
    }

    private static ReportChangeSet? Compare(Dictionary<string, FileStamp> before, Dictionary<string, FileStamp> after)
    {
        var added = after.Keys.Where(path => !before.ContainsKey(path)).Order(StringComparer.Ordinal).ToList();
        var deleted = before.Keys.Where(path => !after.ContainsKey(path)).Order(StringComparer.Ordinal).ToList();
        var modified = after.Where(file => before.TryGetValue(file.Key, out var old) && old != file.Value)
            .Select(file => file.Key).Order(StringComparer.Ordinal).ToList();

        // Editor swap and backup files are not worth a notification.
        added.RemoveAll(IsTemporary);
        deleted.RemoveAll(IsTemporary);
        modified.RemoveAll(IsTemporary);

        return added.Count + deleted.Count + modified.Count == 0 ? null : new ReportChangeSet(added, modified, deleted);
    }

    private static bool IsTemporary(string path) =>
        path.EndsWith('~') || path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".swp", StringComparison.OrdinalIgnoreCase);

    private void Publish(ReportChangeSet change)
    {
        var fired = new List<CancellationTokenSource>();
        lock (_lock)
        {
            foreach (var path in change.Added.Concat(change.Modified).Concat(change.Deleted))
                if (_tokens.Remove(path, out var source)) fired.Add(source);
        }

        // First drop compiled templates, then tell subscribers, so their next render is current.
        foreach (var source in fired) source.Cancel();

        lock (_lock)
        {
            foreach (var subscriber in _subscribers) subscriber.Writer.TryWrite(change);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _native?.Dispose();
            _stopping.Cancel();
            foreach (var subscriber in _subscribers) subscriber.Writer.TryComplete();
            _stopping.Dispose();
            _signal.Dispose();
        }
    }
}
