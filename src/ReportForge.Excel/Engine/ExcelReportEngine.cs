using System.Diagnostics;
using System.Text.Json;
using AspNet.Core.ReportForge.Rendering;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>
/// Renders Excel reports within limits: a few at a time, each for a limited time, none larger than allowed. A report is
/// refused before a workbook is built when its model is over a limit.
/// </summary>
/// <remarks>
/// Building a workbook is synchronous work that cannot be interrupted from outside. So the slot a render holds is given
/// back only when the work has really ended, even if the caller was told it timed out. Otherwise abandoned renders would
/// pile up beyond the number allowed at once.
/// </remarks>
internal sealed class ExcelReportEngine : IExcelReportEngine, IExcelExportEngine, IDisposable
{
    private readonly TemplateStore _store;
    private readonly IExcelTemplateEngine _engine;
    private readonly ExcelReportOptions _options;
    private readonly ExcelLimits _limits;
    private readonly ModelResolver _resolver;
    private readonly JsonModelBinder _json;
    private readonly ExcelModelRegistry _registry;
    private readonly IMemoryLoad _memory;
    private readonly ILogger<ExcelReportEngine> _logger;
    private readonly SemaphoreSlim _slots;

    public ExcelReportEngine(
        TemplateStore store, IExcelTemplateEngine engine, IOptions<ExcelReportOptions> options, ExcelLimits limits,
        IMemoryLoad memory, JsonModelBinder json, ExcelModelRegistry registry, ILogger<ExcelReportEngine> logger)
    {
        _store = store;
        _engine = engine;
        _options = options.Value;
        _limits = limits;
        _resolver = new ModelResolver(limits);
        _memory = memory;
        _json = json;
        _registry = registry;
        _logger = logger;
        _slots = new SemaphoreSlim(_options.MaxConcurrentRenders);
    }

    public void Dispose() => _slots.Dispose();

    // ---- IExcelReportEngine ------------------------------------------------------------------------------------------

    public async Task<byte[]> RenderExcelAsync(string reportPath, object? model = null, ExcelRenderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        await using var buffer = await RenderAsync(reportPath, model, null, options, cancellationToken);
        return buffer.ToArray();
    }

    public async Task RenderExcelToStreamAsync(string reportPath, Stream destination, object? model = null,
        ExcelRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite) throw new ArgumentException("The stream cannot be written to.", nameof(destination));

        // Nothing reaches the destination unless the whole workbook was made.
        await using var buffer = await RenderAsync(reportPath, model, null, options, cancellationToken);
        buffer.Position = 0;
        await buffer.CopyToAsync(destination, cancellationToken);
    }

    public async Task<byte[]> RenderExcelFromJsonAsync(string reportPath, string json, ExcelRenderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        await using var buffer = await RenderAsync(reportPath, null, json, options, cancellationToken);
        return buffer.ToArray();
    }

    public async Task RenderExcelFromJsonToStreamAsync(string reportPath, string json, Stream destination,
        ExcelRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite) throw new ArgumentException("The stream cannot be written to.", nameof(destination));

        await using var buffer = await RenderAsync(reportPath, null, json, options, cancellationToken);
        buffer.Position = 0;
        await buffer.CopyToAsync(destination, cancellationToken);
    }

    // ---- IExcelExportEngine --------------------------------------------------------------------------------------------

    public async Task ExportAsync<TRow>(string reportPath, IAsyncEnumerable<TRow> rows, Stream destination,
        ExcelRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite) throw new ArgumentException("The stream cannot be written to.", nameof(destination));

        // The workbook is made in a file of its own that only this process can read, and copied out when it is whole:
        // memory does not grow with the rows, and a failure part-way leaves the destination untouched. The file belongs to
        // the work: it is closed by the work when that really ends, never while a writer may still be using it.
        var handoff = new TemporaryHandoff();
        var total = Stopwatch.StartNew();
        long count;
        try
        {
            count = await RunStreamAsync("export", options?.Timeout, async ct =>
            {
                var template = _store.Get(reportPath, options?.Tenant);
                if (!_store.IsStreaming(template))
                    throw new ReportTemplateException($"'{reportPath}' is not marked as a streaming export: add a '{Path.GetFileName(template.Path)}.meta.json' containing {{ \"mode\": \"stream\" }}.");

                var temporary = TemporaryWorkbook.Create();
                long written;
                try
                {
                    written = await StreamingExcelWriter.WriteAsync(template.Bytes, temporary.Stream, rows, _limits, CellWriteRules.From(_options), ct);
                }
                catch
                {
                    await temporary.DisposeAsync();
                    throw;
                }
                if (!handoff.TryGive(temporary)) await temporary.DisposeAsync();     // the caller has stopped waiting
                return written;
            }, cancellationToken);
        }
        catch
        {
            if (handoff.Abandon() is { } orphan) await orphan.DisposeAsync();
            throw;
        }

        var temporary = handoff.Take() ?? throw new InvalidOperationException("The workbook was not kept.");
        await using var _ = temporary;
        ExcelTelemetry.Rows.Record(count);
        ExcelTelemetry.OutputBytes.Record(temporary.Stream.Length);
        _logger.LogDebug("Exported an Excel report: {Rows} rows, {Bytes} bytes, {Milliseconds} ms.", count, temporary.Stream.Length, total.ElapsedMilliseconds);

        temporary.Stream.Position = 0;
        await temporary.Stream.CopyToAsync(destination, cancellationToken);
    }

    /// <summary>Passes a finished temporary file from the work to the caller, or to disposal when the caller gave up first.</summary>
    private sealed class TemporaryHandoff
    {
        private readonly object _gate = new();
        private TemporaryWorkbook? _file;
        private bool _abandoned;

        public bool TryGive(TemporaryWorkbook file)
        {
            lock (_gate)
            {
                if (_abandoned) return false;
                _file = file;
                return true;
            }
        }

        public TemporaryWorkbook? Abandon()
        {
            lock (_gate)
            {
                _abandoned = true;
                var file = _file;
                _file = null;
                return file;
            }
        }

        public TemporaryWorkbook? Take()
        {
            lock (_gate)
            {
                var file = _file;
                _file = null;
                return file;
            }
        }
    }

    // ---- rendering ---------------------------------------------------------------------------------------------------

    private sealed record Rendered(LimitedMemoryStream Buffer, long Rows, long Cells);

    private async Task<LimitedMemoryStream> RenderAsync(
        string reportPath, object? model, string? json, ExcelRenderOptions? options, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        var total = Stopwatch.StartNew();
        var rendered = await RunAsync("render", options?.Timeout,
            ct => WithModel(reportPath, model, json, options, null, ct, (template, resolved) => Build(template, resolved, options, ct)),
            cancellationToken);

        ExcelTelemetry.Rows.Record(rendered.Rows);
        ExcelTelemetry.Cells.Record(rendered.Cells);
        ExcelTelemetry.OutputBytes.Record(rendered.Buffer.Length);
        _logger.LogDebug("Rendered an Excel report: {Rows} rows, {Cells} cells, {Bytes} bytes, {Milliseconds} ms.",
            rendered.Rows, rendered.Cells, rendered.Buffer.Length, total.ElapsedMilliseconds);
        return rendered.Buffer;
    }

    /// <summary>
    /// Runs <paramref name="work"/> in a render slot, for a limited time, and records how it ended. The work is
    /// synchronous and cannot be interrupted from outside: the slot goes back only when it has really ended.
    /// </summary>
    internal Task<T> RunAsync<T>(string operation, TimeSpan? timeoutOverride, Func<CancellationToken, T> work, CancellationToken cancellationToken) =>
        RunCoreAsync(operation, timeoutOverride, token => Task.FromResult(work(token)), cancellationToken);

    /// <summary>Like <see cref="RunAsync{T}"/>, for work that awaits (reading rows from a database): the slot goes back when it ends.</summary>
    internal Task<T> RunStreamAsync<T>(string operation, TimeSpan? timeoutOverride, Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken) =>
        RunCoreAsync(operation, timeoutOverride, work, cancellationToken);

    private async Task<T> RunCoreAsync<T>(string operation, TimeSpan? timeoutOverride, Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        var timeout = timeoutOverride ?? _options.RenderTimeout;
        if (timeout <= TimeSpan.Zero || timeout > ExcelReportOptionsValidator.LongestTimeout)
            throw new ArgumentOutOfRangeException(nameof(timeoutOverride), "The time limit must be positive and at most 30 minutes.");
        cancellationToken.ThrowIfCancellationRequested();

        using var activity = ExcelTelemetry.Source.StartActivity("ReportForge.Excel." + operation);
        var total = Stopwatch.StartNew();
        var outcome = "error";
        try
        {
            RejectWhenLowOnMemory();

            var waiting = Stopwatch.StartNew();
            if (!await _slots.WaitAsync(_options.QueueWaitTimeout, cancellationToken))
                throw new ReportBusyException(
                    $"All {_options.MaxConcurrentRenders} Excel render slots were busy for {_options.QueueWaitTimeout.TotalSeconds:0.#} seconds. Try again shortly.");
            ExcelTelemetry.QueueMilliseconds.Record(waiting.Elapsed.TotalMilliseconds);

            // From here the slot belongs to the work, and goes back when the work ends. Until the work is started, any
            // failure (a timer that cannot be made, say) gives it back here.
            var started = false;
            CancellationTokenSource? timer = null, linked = null;
            Task<T> task;
            try
            {
                timer = new CancellationTokenSource(timeout);
                linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
                var token = linked.Token;
                task = Task.Run(() => work(token), CancellationToken.None);
                started = true;
            }
            finally
            {
                if (!started)
                {
                    linked?.Dispose();
                    timer?.Dispose();
                    _slots.Release();
                }
            }
            using var timerScope = timer;
            using var linkedScope = linked;
            _ = task.ContinueWith(static (finished, slots) =>
            {
                ((SemaphoreSlim)slots!).Release();
                _ = finished.Exception;        // seen, so that a render nobody waits for any more cannot fault the finalizer thread
            }, _slots, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

            T result;
            try
            {
                result = await task.WaitAsync(linked!.Token);
            }
            catch (OperationCanceledException) when (timer!.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                outcome = "timeout";
                throw new ReportExcelException(
                    $"Rendering took longer than the {timeout.TotalSeconds:0.#} seconds allowed, and was stopped.");
            }
            outcome = "ok";
            return result;
        }
        catch (OperationCanceledException)
        {
            if (outcome != "timeout") outcome = "cancelled";
            throw;
        }
        catch (ReportBusyException)
        {
            outcome = "busy";
            throw;
        }
        catch (ReportLimitExceededException)
        {
            outcome = "limit";
            throw;
        }
        catch (ReportExcelException) when (outcome == "timeout")
        {
            throw;
        }
        catch (ReportException)
        {
            outcome = "rejected";       // path, template or model problems: the caller's to fix, not a failure of the library
            throw;
        }
        catch (Exception e)
        {
            // What the library underneath says may mention values; the caller gets a message without them.
            _logger.LogDebug(e, "An Excel report could not be produced.");
            throw new ReportExcelException("The Excel workbook could not be produced.", e);
        }
        finally
        {
            ExcelTelemetry.RenderMilliseconds.Record(total.Elapsed.TotalMilliseconds);
            ExcelTelemetry.Renders.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
            activity?.SetTag("reportforge.excel.outcome", outcome);
        }
    }

    /// <summary>
    /// Finds the template, binds the model (reading JSON when given), and settles counts and limits before anything is
    /// built. The JSON tree stays alive while <paramref name="use"/> runs. With a <paramref name="findingsMode"/>, JSON
    /// that does not fit the template is not refused here: a tool reads the problems itself and shows all of them.
    /// </summary>
    internal T WithModel<T>(
        string reportPath, object? model, string? json, ExcelRenderOptions? options, JsonModelBinding? findingsMode,
        CancellationToken ct, Func<PreparedTemplate, ResolvedModel, T> use)
    {
        var template = _store.Get(reportPath, options?.Tenant);
        if (_store.IsStreaming(template))
            throw new ReportTemplateException($"'{reportPath}' is a streaming export (its .meta.json says \"stream\"): use IExcelExportEngine.ExportAsync, not a render.");
        ct.ThrowIfCancellationRequested();

        JsonDocument? document = null;
        try
        {
            var lenient = false;
            if (json is not null)
            {
                var binding = findingsMode ?? options?.JsonBinding ?? JsonModelBinding.Complete;
                var bytes = _json.ToBytes(json);
                if (_registry.TryGet(reportPath, out var modelType))
                {
                    _json.CheckShape(bytes);
                    model = DynamicJsonModelBinder.FromJson(modelType, json, binding);
                }
                else
                {
                    document = _json.Parse(bytes);
                    model = document.RootElement;
                    // A tool that asks for findings reads the problems itself, and the model is bound as leniently as possible.
                    if (findingsMode is null) _json.Check(template.Plan, template.Contract, document.RootElement, binding);
                    lenient = findingsMode is not null || binding == JsonModelBinding.Lenient;
                }
                ct.ThrowIfCancellationRequested();
            }

            // Counts and limits are settled here, before any workbook exists.
            var resolved = _resolver.Resolve(template.Plan, model, lenient);
            ct.ThrowIfCancellationRequested();
            return use(template, resolved);
        }
        finally
        {
            document?.Dispose();
        }
    }

    private Rendered Build(PreparedTemplate template, ResolvedModel resolved, ExcelRenderOptions? options, CancellationToken ct)
    {
        var buffer = new LimitedMemoryStream(_limits.MaxOutputBytes);
        try
        {
            _engine.Render(template.Bytes, template.Plan, resolved,
                new RenderSettings(_options.EvaluateFormulasOnSave, options?.DocumentTitle), buffer, ct);
        }
        catch
        {
            var limitReached = buffer.LimitReached;
            buffer.Dispose();
            // The library underneath may wrap the error that the full buffer raised.
            if (limitReached) throw new ReportLimitExceededException("MaxOutputBytes", _limits.MaxOutputBytes + 1, _limits.MaxOutputBytes);
            throw;
        }
        return new Rendered(buffer, resolved.LargestSheetRows, resolved.Cells);
    }

    internal IExcelTemplateEngine TemplateEngine => _engine;

    int IExcelReportEngine.MaxRows => _limits.MaxRows;

    /// <summary>Whether the report is a streaming export (its <c>.meta.json</c> says so).</summary>
    internal bool IsStreamingExport(string reportPath, string? tenant) => _store.IsStreaming(_store.Get(reportPath, tenant));
    internal TemplateStore Templates => _store;
    internal ExcelReportOptions Options => _options;
    internal ExcelLimits Limits => _limits;

    private void RejectWhenLowOnMemory()
    {
        var threshold = _options.MemoryLoadRejectThreshold;
        if (threshold > 0 && _memory.Fraction >= threshold)
            throw new ReportBusyException("The server is short of memory. Try again shortly.");
    }
}
