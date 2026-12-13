using Microsoft.Extensions.Logging;
using AspNet.Core.ReportForge.Security;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>A template that has been checked and read: its bytes, what it holds, and where its placeholders are.</summary>
internal sealed record PreparedTemplate(string Path, byte[] Bytes, TemplateInspection Inspection, TemplatePlan Plan)
{
    /// <summary>What the template expects of its data.</summary>
    public ModelContract Contract { get; } = ModelContract.From(Plan);
}

/// <summary>
/// Finds templates in the reports directory by the same rules as Razor reports (paths, tenants, links, letter case),
/// checks them once, and keeps the result. What is kept is the template's bytes and plan, never a workbook: workbooks are
/// changed while rendering and cannot be shared between renders.
/// </summary>
internal sealed class TemplateStore(
    ReportPathResolver paths, TemplatePackageInspector inspector, IExcelTemplateEngine engine, ExcelLimits limits,
    ILogger<TemplateStore> logger)
{
    private const int MaxCachedTemplates = 128;
    private const long MaxCachedBytes = 128L * 1024 * 1024;
    private const int ReadAttempts = 4;

    // A file saved within this long may be saved again with the same size and time; it is read again until it settles.
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(2);

    private sealed class Entry(PreparedTemplate prepared, DateTime changed, long length)
    {
        public PreparedTemplate Prepared { get; } = prepared;
        public DateTime Changed { get; } = changed;
        public long Length { get; } = length;
        public long LastUsed;
    }

    private readonly Dictionary<string, Entry> _cache = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private long _clock;
    private long _cachedBytes;

    internal int CachedTemplates { get { lock (_lock) return _cache.Count; } }

    /// <exception cref="ReportPathException">The path is not an .xlsx inside the reports directory.</exception>
    /// <exception cref="ReportNotFoundException">There is no such template.</exception>
    /// <exception cref="ReportTemplateException">The template is not allowed or its placeholders are not valid.</exception>
    /// <exception cref="ReportLimitExceededException">The template is larger than a limit.</exception>
    public PreparedTemplate Get(string reportPath, string? tenant)
    {
        var (requested, replacement) = paths.ResolveTemplate(reportPath, ".xlsx", tenant);

        // Layouts, partials and hidden folders are not reports.
        if (requested.Split('/').Any(part => part.StartsWith('_') || part.StartsWith('.')) || System.IO.Path.GetFileName(requested).StartsWith("~$", StringComparison.Ordinal))
            throw new ReportNotFoundException(reportPath);

        var onDisk = paths.AsOnDisk(replacement) ?? throw new ReportNotFoundException(reportPath);
        var info = new FileInfo(System.IO.Path.Combine(paths.Root, onDisk));
        if (!info.Exists) throw new ReportNotFoundException(reportPath);
        ExcelLimits.Enforce("MaxTemplateBytes", info.Length, limits.MaxTemplateBytes);

        lock (_lock)
        {
            if (_cache.TryGetValue(onDisk, out var entry))
            {
                if (entry.Changed == info.LastWriteTimeUtc && entry.Length == info.Length)
                {
                    entry.LastUsed = ++_clock;
                    ExcelTelemetry.TemplateCache.Add(1, new KeyValuePair<string, object?>("result", "hit"));
                    return entry.Prepared;
                }
                Remove(onDisk, entry);
            }
        }
        ExcelTelemetry.TemplateCache.Add(1, new KeyValuePair<string, object?>("result", "miss"));

        var prepared = Load(onDisk, info);
        if (DateTime.UtcNow - info.LastWriteTimeUtc > SettleTime) Keep(onDisk, prepared, info);
        return prepared;
    }

    private PreparedTemplate Load(string path, FileInfo info)
    {
        var bytes = Read(info);
        ExcelLimits.Enforce("MaxTemplateBytes", bytes.Length, limits.MaxTemplateBytes);
        var inspection = inspector.Inspect(bytes);          // before anything opens the file
        var plan = engine.Analyse(bytes);
        logger.LogDebug("Prepared Excel template {Path}: {Sheets} sheets, {Placeholders} placeholders, {Regions} regions.",
            path, plan.Sheets.Count, plan.Placeholders.Count, plan.RegionCount);
        return new PreparedTemplate(path, bytes, inspection, plan);
    }

    // Excel and file-sync tools hold a file open while a designer saves it, so a short wait and a retry are normal.
    private static byte[] Read(FileInfo info)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                return bytes;
            }
            catch (IOException) when (attempt < ReadAttempts)
            {
                Thread.Sleep(50 * attempt);
            }
            catch (FileNotFoundException)
            {
                throw new ReportNotFoundException(info.Name);
            }
        }
    }

    private void Keep(string path, PreparedTemplate prepared, FileInfo info)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(path, out var existing)) Remove(path, existing);
            while (_cache.Count >= MaxCachedTemplates || (_cache.Count > 0 && _cachedBytes + prepared.Bytes.Length > MaxCachedBytes))
            {
                var oldest = _cache.MinBy(pair => pair.Value.LastUsed);
                Remove(oldest.Key, oldest.Value);
            }
            _cache[path] = new Entry(prepared, info.LastWriteTimeUtc, info.Length) { LastUsed = ++_clock };
            _cachedBytes += prepared.Bytes.Length;
        }
    }

    private void Remove(string path, Entry entry)
    {
        if (_cache.Remove(path)) _cachedBytes -= entry.Prepared.Bytes.Length;
    }
}
