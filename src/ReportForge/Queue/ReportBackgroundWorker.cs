using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Queue;

/// <summary>Renders queued reports and removes expired ones.</summary>
internal sealed class ReportBackgroundWorker(
    ReportQueue queue, IReportEngine engine, IReportJobStore jobs, IReportBlobStore blobs,
    IOptions<ReportQueueOptions> settings, IOptions<ReportForgeOptions> reportSettings,
    IOptions<HostOptions> hostSettings, ILogger<ReportBackgroundWorker> logger,
    IExcelReportEngine? excel = null) : BackgroundService
{
    private const string Interrupted = "The application stopped before the report finished.";
    private readonly ReportQueueOptions _options = settings.Value;
    // Jobs whose state the store would not take. Left alone they would look unfinished for good. A store that
    // goes on refusing is given up on, so that this list cannot grow or be retried for ever.
    private const int MaxUnrecorded = 1000;
    private const int MaxRecordAttempts = 10;
    private readonly ConcurrentDictionary<string, (ReportJob Job, int Attempts)> _unrecorded = new(StringComparer.Ordinal);

    internal int UnrecordedCount => _unrecorded.Count;

    // Cancelled when the host's time to stop has run out: renders still going are then given back to the queue.
    private readonly CancellationTokenSource _abort = new();

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (queue.Durable is not null)
        {
            // Jobs left running by an earlier run are not failed here: their leases pass and they are queued again.
            var longest = _options.PdfTimeout > _options.ExcelTimeout ? _options.PdfTimeout : _options.ExcelTimeout;
            if (hostSettings.Value.ShutdownTimeout < longest)
                logger.LogWarning(
                    "The host waits {Wait} for work to stop, less than the longest report timeout of {Timeout}. A report still being made " +
                    "when the application stops is printed again after it starts. Raise HostOptions.ShutdownTimeout to avoid that.",
                    hostSettings.Value.ShutdownTimeout, longest);
            await base.StartAsync(cancellationToken);
            return;
        }
        // Left by an earlier run, if the job store kept them. Their data is gone, so they cannot run.
        // Jobs queued by this run, even before the application started, are left alone. The store is assumed to
        // belong to this one instance (see IReportJobStore): a job another instance is running would be failed too.
        foreach (var job in await jobs.ListAsync(cancellationToken))
            if (!job.IsFinished && job.CreatedAt < queue.StartedAt) await FailAsync(job, Interrupted);
        await base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // The host gives a limited time. Past it, stop what is printing and hand the jobs back.
        using var expiry = cancellationToken.Register(static state => ((CancellationTokenSource)state!).Cancel(), _abort);
        await base.StopAsync(cancellationToken);
        if (queue.Durable is not null && ExecuteTask is { IsCompleted: false } running)
            await Task.WhenAny(running, Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None));
    }

    public override void Dispose()
    {
        _abort.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (queue.Durable is { } durable)
        {
            await ExecuteDurableAsync(durable, stoppingToken);
            return;
        }
        var workers = _options.Workers ?? Math.Max(1, reportSettings.Value.MaxConcurrentPdfRenders / 2);
        var tasks = Enumerable.Range(0, workers).Select(_ => Task.Run(() => WorkAsync(stoppingToken), CancellationToken.None))
            .Append(CleanAsync(stoppingToken)).ToList();
        try
        {
            await Task.WhenAll(tasks);
        }
        finally
        {
            queue.Complete();
            while (queue.Reader.TryRead(out var waiting)) await FailAsync(waiting.Job, Interrupted);
        }
    }

    private async Task WorkAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var item in queue.Reader.ReadAllAsync(stoppingToken))
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    await FailAsync(item.Job, Interrupted);
                    break;
                }
                try
                {
                    await RenderAsync(item, stoppingToken);
                }
                catch (Exception ex)
                {
                    // The job store failed. One job must not end the worker.
                    logger.LogError(ex, "Report job {Job} could not be recorded.", item.Job.Id);
                    if (_unrecorded.Count < MaxUnrecorded) _unrecorded[item.Job.Id] = (item.Job, 0);
                    else logger.LogError(
                        "Report job {Job} will stay unfinished in the job store: {Count} jobs already could not be recorded.",
                        item.Job.Id, MaxUnrecorded);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RenderAsync(QueuedReport item, CancellationToken stoppingToken)
    {
        var (job, submission) = item;
        await queue.UpdateAsync(job with { State = ReportJobState.Running });

        var options = submission.Options ?? new PdfRenderOptions();
        if (job.Format != ReportFormat.Excel) options = options with { Timeout = options.Timeout ?? _options.PdfTimeout };   // Excel applies its own default, only when the authorizer set none
        try
        {
            var size = await blobs.WriteAsync(job.Id, (file, ct) => job.Format == ReportFormat.Excel
                ? RenderExcelAsync(job.ReportPath, submission.Json, submission.Model, options, file, ct)
                : submission.Json is { } json
                    ? engine.RenderPdfFromJsonToStreamAsync(submission.ReportPath, json, file, options, ct)
                    : engine.RenderPdfToStreamAsync(submission.ReportPath, file, submission.Model, options, ct), stoppingToken);

            await queue.UpdateAsync(job with
            {
                State = ReportJobState.Completed, FinishedAt = DateTimeOffset.UtcNow, Size = size,
            });
        }
        catch (Exception ex)
        {
            var stopped = stoppingToken.IsCancellationRequested;
            if (!stopped) logger.LogError(ex, "Report job {Job} ({Report}) failed.", job.Id, job.ReportPath);
            await FailAsync(job, stopped ? Interrupted : ex.Message);
        }
    }


    // ---- Jobs kept in a durable store: the store is the queue, and this process is one of possibly several workers.

    private async Task ExecuteDurableAsync(IDurableReportJobStore store, CancellationToken stoppingToken)
    {
        var workers = _options.Workers ?? Math.Max(1, reportSettings.Value.MaxConcurrentPdfRenders / 2);
        // Several processes may share the store: each worker needs a name of its own.
        var instance = $"{Environment.MachineName[..Math.Min(Environment.MachineName.Length, 30)]}.{Environment.ProcessId}.{Guid.NewGuid().ToString("N")[..8]}";
        var tasks = Enumerable.Range(0, workers)
            .Select(i => Task.Run(() => WorkDurableAsync(store, $"{instance}.{i}", stoppingToken), CancellationToken.None))
            .Append(SweepAsync(store, stoppingToken)).Append(CleanAsync(stoppingToken)).ToList();
        await Task.WhenAll(tasks);
    }

    /// <summary>Gives jobs back to the queue whose workers disappeared, or fails those that keep doing so.</summary>
    private async Task SweepAsync(IDurableReportJobStore store, CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.PollInterval);
        try
        {
            do
            {
                try
                {
                    // A worker that died after storing the PDF, before saying so, has finished: do not print it again.
                    var abandoned = new List<string>();
                    foreach (var id in await store.ListExpiredAsync(stoppingToken))
                    {
                        if (await blobs.GetLengthAsync(id, stoppingToken) is not { } size) abandoned.Add(id);
                        else if (await store.CompleteExpiredAsync(id, size, stoppingToken))
                        {
                            logger.LogWarning("Report job {Job} had been printed before its worker disappeared; recorded as completed.", id);
                            queue.NotifyChanged(id);
                        }
                    }
                    // Only those looked at: a lease that ran out meanwhile is looked at, PDF included, on the next pass.
                    var changed = abandoned.Count == 0
                        ? []
                        : await store.RequeueExpiredAsync(abandoned, _options.MaxAttempts, stoppingToken);
                    foreach (var id in changed)
                    {
                        logger.LogWarning("Report job {Job} lost its worker and was returned to the queue or failed.", id);
                        queue.NotifyChanged(id);
                    }
                    if (changed.Count > 0) queue.SignalWork();
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Abandoned report jobs could not be looked for.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task WorkDurableAsync(IDurableReportJobStore store, string workerId, CancellationToken stoppingToken)
    {
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            // Taken before looking, so that a job queued in between is not waited for until the next poll.
            var wake = queue.WorkAvailable;
            ClaimedReportJob? claimed;
            try
            {
                // Not cancellable: once the store has handed a job over, it must not be dropped half way.
                claimed = await store.ClaimNextAsync(workerId, _options.LeaseDuration, CancellationToken.None);
                failures = 0;
            }
            catch (Exception ex)
            {
                // The database being away must not end the worker. Say so once, and look again at a growing interval.
                if (failures++ == 0) logger.LogError(ex, "Report jobs cannot be taken from the store; trying again.");
                await PauseAsync(TimeSpan.FromTicks(Math.Min(_options.PollInterval.Ticks << Math.Min(failures, 4), TimeSpan.FromSeconds(30).Ticks)), stoppingToken);
                continue;
            }

            if (claimed is null)
            {
                try { await wake.WaitAsync(_options.PollInterval, stoppingToken); }
                catch (TimeoutException) { }
                catch (OperationCanceledException) { }
                continue;
            }
            await RunClaimedAsync(store, workerId, claimed, stoppingToken);
        }
    }

    private static async Task PauseAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        try { await Task.Delay(delay, stoppingToken); }
        catch (OperationCanceledException) { }
    }

    private sealed class Lease
    {
        public volatile bool Lost;
    }

    private async Task RunClaimedAsync(
        IDurableReportJobStore store, string workerId, ClaimedReportJob claimed, CancellationToken stoppingToken)
    {
        var job = claimed.Job;
        queue.NotifyChanged(job.Id);
        if (stoppingToken.IsCancellationRequested)
        {
            // Taken just as the application began to stop: nothing was done, so nothing is lost by giving it back.
            await ReleaseAsync(store, workerId, job.Id);
            return;
        }

        var lease = new Lease();
        using var render = CancellationTokenSource.CreateLinkedTokenSource(_abort.Token);
        using var heartbeatStop = new CancellationTokenSource();
        var heartbeat = HeartbeatAsync(store, workerId, job.Id, lease, render, heartbeatStop.Token);
        try
        {
            var options = claimed.Payload.OptionsJson is { } text
                ? JsonSerializer.Deserialize<PdfRenderOptions>(text) ?? new PdfRenderOptions()
                : new PdfRenderOptions();
            if (job.Format != ReportFormat.Excel) options = options with { Timeout = options.Timeout ?? _options.PdfTimeout };   // Excel applies its own default, only when the authorizer set none
            var json = claimed.Payload.Json;
            var size = await blobs.WriteAsync(job.Id, (file, ct) => job.Format == ReportFormat.Excel
                ? RenderExcelAsync(job.ReportPath, json, null, options, file, ct)
                : json is not null
                    ? engine.RenderPdfFromJsonToStreamAsync(job.ReportPath, json, file, options, ct)
                    : engine.RenderPdfToStreamAsync(job.ReportPath, file, null, options, ct), render.Token);

            await StopHeartbeatAsync(heartbeatStop, heartbeat);
            try
            {
                if (!await store.CompleteAsync(job.Id, workerId, size, CancellationToken.None))
                    logger.LogWarning("Report job {Job} finished after its lease had passed to another worker; this result is dropped.", job.Id);
            }
            catch (Exception ex)
            {
                // The PDF exists but the store would not say so. Its lease passes and the job is tried again.
                logger.LogError(ex, "Report job {Job} was printed but could not be recorded as completed.", job.Id);
            }
            queue.NotifyChanged(job.Id);
        }
        catch (Exception ex)
        {
            await StopHeartbeatAsync(heartbeatStop, heartbeat);
            if (lease.Lost)
            {
                // Someone else has it now. Whatever it needed from the store is theirs to record. The PDF, if any was
                // written, is the same report under the same name.
                logger.LogWarning("Report job {Job} lost its lease while printing; it runs elsewhere.", job.Id);
            }
            else if (_abort.IsCancellationRequested)
            {
                await ReleaseAsync(store, workerId, job.Id);
            }
            else
            {
                logger.LogError(ex, "Report job {Job} ({Report}) failed.", job.Id, job.ReportPath);
                try { await store.FailAsync(job.Id, workerId, ex.Message, CancellationToken.None); }
                catch (Exception storeEx) { logger.LogError(storeEx, "Report job {Job} could not be recorded as failed; its lease will pass and it will be tried again.", job.Id); }
                queue.NotifyChanged(job.Id);
            }
        }
    }

    private async Task ReleaseAsync(IDurableReportJobStore store, string workerId, string jobId)
    {
        try
        {
            await store.ReleaseAsync(jobId, workerId, CancellationToken.None);
            logger.LogInformation("Report job {Job} was returned to the queue because the application is stopping.", jobId);
        }
        catch (Exception ex)
        {
            // Not fatal: the lease passes and the job is queued again.
            logger.LogWarning(ex, "Report job {Job} could not be returned to the queue.", jobId);
        }
        queue.NotifyChanged(jobId);
    }

    private static async Task StopHeartbeatAsync(CancellationTokenSource stop, Task heartbeat)
    {
        await stop.CancelAsync();
        await heartbeat;
    }

    /// <summary>Keeps the lease while printing. If another worker has taken the job, stops the print.</summary>
    private async Task HeartbeatAsync(
        IDurableReportJobStore store, string workerId, string jobId, Lease lease, CancellationTokenSource render,
        CancellationToken stop)
    {
        using var timer = new PeriodicTimer(_options.LeaseDuration / 3);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                try
                {
                    if (!await store.RenewLeaseAsync(jobId, workerId, _options.LeaseDuration, stop))
                    {
                        lease.Lost = true;
                        await render.CancelAsync();
                        return;
                    }
                }
                catch (Exception ex) when (!stop.IsCancellationRequested)
                {
                    // Not knowing is not losing: keep trying until the lease would have run out anyway.
                    logger.LogWarning(ex, "The lease of report job {Job} could not be renewed.", jobId);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
    }

    // The tenant and JSON binding carry over from the job's options; page settings are for PDF only.
    private Task RenderExcelAsync(string reportPath, string? json, object? model, PdfRenderOptions pdf, Stream file, CancellationToken ct)
    {
        if (excel is null) throw new InvalidOperationException("Rendering an Excel report needs the Excel package: call AddExcelReports().");
        var options = new ExcelRenderOptions { Tenant = pdf.Tenant, JsonBinding = pdf.JsonBinding, Timeout = pdf.Timeout ?? _options.ExcelTimeout };
        return json is not null
            ? excel.RenderExcelFromJsonToStreamAsync(reportPath, json, file, options, ct)
            : excel.RenderExcelToStreamAsync(reportPath, file, model, options, ct);
    }

    private Task FailAsync(ReportJob job, string error) => queue.UpdateAsync(
        job with { State = ReportJobState.Failed, FinishedAt = DateTimeOffset.UtcNow, Error = error });

    private async Task RecordFailuresAsync(CancellationToken stoppingToken)
    {
        foreach (var (id, (job, attempts)) in _unrecorded)
        {
            // Each on its own: one record the store will not take must not keep the others, or expiry, waiting.
            try
            {
                if (await jobs.FindAsync(id, stoppingToken) is { IsFinished: false })
                    await FailAsync(job, "The report's progress could not be recorded.");
                _unrecorded.TryRemove(id, out _);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                if (attempts + 1 >= MaxRecordAttempts)
                {
                    _unrecorded.TryRemove(id, out _);
                    logger.LogError(ex,
                        "Report job {Job} could not be recorded after {Attempts} attempts and is given up on; " +
                        "its record in the job store may stay unfinished.", id, MaxRecordAttempts);
                }
                else
                {
                    _unrecorded[id] = (job, attempts + 1);
                    logger.LogWarning(ex, "Report job {Job} still could not be recorded.", id);
                }
            }
        }
    }

    private async Task CleanAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromTicks(Math.Clamp(
            _options.Retention.Ticks / 4, TimeSpan.FromMilliseconds(100).Ticks, TimeSpan.FromMinutes(5).Ticks));
        using var timer = new PeriodicTimer(interval);
        try
        {
            do
            {
                try
                {
                    await RecordFailuresAsync(stoppingToken);
                    var limit = DateTimeOffset.UtcNow - _options.Retention;
                    foreach (var job in await jobs.ListAsync(stoppingToken))
                        if (job.IsFinished && job.FinishedAt < limit) await queue.RemoveAsync(job, stoppingToken);
                    await blobs.DeleteExpiredAsync(limit, stoppingToken);
                }
                // A timeout inside a store also surfaces as a cancellation, and must not end the cleaning. While
                // stopping, whatever a store throws is of no consequence.
                catch (Exception ex)
                {
                    if (!stoppingToken.IsCancellationRequested) logger.LogWarning(ex, "Expired report jobs could not be removed.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
