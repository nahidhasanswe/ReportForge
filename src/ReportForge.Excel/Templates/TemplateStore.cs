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

    /// <summary>
    /// The template file as it is on disk, found by the same path rules as <see cref="Get"/> but not inspected or parsed, so that a template
    /// that cannot be opened can still be downloaded or replaced.
    /// </summary>
    /// <exception cref="ReportPathException">The path is not an .xlsx inside the reports directory.</exception>
    /// <exception cref="ReportNotFoundException">There is no such template.</exception>
    /// <exception cref="ReportLimitExceededException">The file is larger than <c>MaxTemplateBytes</c>.</exception>
    public byte[] ReadRaw(string reportPath, string? tenant)
    {
        var (requested, replacement) = paths.ResolveTemplate(reportPath, ".xlsx", tenant);
        if (requested.Split('/').Any(part => part.StartsWith('_') || part.StartsWith('.')) || System.IO.Path.GetFileName(requested).StartsWith("~$", StringComparison.Ordinal))
            throw new ReportNotFoundException(reportPath);
        var onDisk = paths.AsOnDisk(replacement) ?? throw new ReportNotFoundException(reportPath);
        var info = new FileInfo(System.IO.Path.Combine(paths.Root, onDisk));
        if (!info.Exists) throw new ReportNotFoundException(reportPath);
        ExcelLimits.Enforce("MaxTemplateBytes", info.Length, limits.MaxTemplateBytes);
        var bytes = Read(info);
        ExcelLimits.Enforce("MaxTemplateBytes", bytes.Length, limits.MaxTemplateBytes);
        return bytes;
    }

    private const int MaxMetaBytes = 4096;

    /// <summary>
    /// Whether the template's <c>{name}.xlsx.meta.json</c> makes it a streaming export. Read each time (it is a few bytes), so that
    /// changing it takes effect at once. A link, a large file or an unknown mode is refused.
    /// </summary>
    /// <exception cref="ReportTemplateException">The file is not a valid description.</exception>
    public bool IsStreaming(PreparedTemplate template)
    {
        var info = new FileInfo(System.IO.Path.Combine(paths.Root, template.Path + ".meta.json"));
        if (!info.Exists) return false;
        if (info.LinkTarget is not null || info.Length > MaxMetaBytes)
            throw new ReportTemplateException($"The file '{info.Name}' is a link or larger than {MaxMetaBytes:N0} bytes, which is not allowed.");
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(info.FullName),
                new System.Text.Json.JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip, MaxDepth = 8 });
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) throw new FormatException();
            if (!document.RootElement.TryGetProperty("mode", out var mode)) return false;
            return mode.ValueKind == System.Text.Json.JsonValueKind.String && mode.GetString() switch
            {
                "stream" => true,
                "document" => false,
                _ => throw new FormatException(),
            };
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or FormatException or InvalidOperationException)
        {
            throw new ReportTemplateException($"'{info.Name}' must be a JSON object whose \"mode\" is \"stream\" or \"document\".");
        }
        catch (IOException)
        {
            throw new ReportTemplateException($"'{info.Name}' could not be read.");
        }
    }

    private PreparedTemplate Load(string path, FileInfo info) => Prepare(path, Read(info));

    /// <summary>
    /// Checks template bytes exactly as a file in the reports directory is checked, and reads their placeholders. Nothing is cached or
    /// written: the studio uses it to refuse an upload before it reaches the disk.
    /// </summary>
    /// <exception cref="ReportTemplateException">The template is not allowed or its placeholders are not valid.</exception>
    /// <exception cref="ReportLimitExceededException">The template is larger than a limit.</exception>
    internal PreparedTemplate Prepare(string path, byte[] bytes)
    {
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
