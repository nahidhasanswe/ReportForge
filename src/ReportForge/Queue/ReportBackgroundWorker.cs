using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Queue;

/// <summary>Renders queued reports and removes expired ones.</summary>
internal sealed class ReportBackgroundWorker(
    ReportQueue queue, IReportEngine engine, IReportJobStore jobs, IReportBlobStore blobs,
    IOptions<ReportQueueOptions> settings, IOptions<ReportForgeOptions> reportSettings,
    ILogger<ReportBackgroundWorker> logger) : BackgroundService
{
    private const string Interrupted = "The application stopped before the report finished.";
    private readonly ReportQueueOptions _options = settings.Value;
    // Jobs whose state the store would not take. Left alone they would look unfinished for good. A store that
    // goes on refusing is given up on, so that this list cannot grow or be retried for ever.
    private const int MaxUnrecorded = 1000;
    private const int MaxRecordAttempts = 10;
    private readonly ConcurrentDictionary<string, (ReportJob Job, int Attempts)> _unrecorded = new(StringComparer.Ordinal);

    internal int UnrecordedCount => _unrecorded.Count;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        // Left by an earlier run, if the job store kept them. Their data is gone, so they cannot run.
        // Jobs queued by this run, even before the application started, are left alone. The store is assumed to
        // belong to this one instance (see IReportJobStore): a job another instance is running would be failed too.
        foreach (var job in await jobs.ListAsync(cancellationToken))
            if (!job.IsFinished && job.CreatedAt < queue.StartedAt) await FailAsync(job, Interrupted);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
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
        options = options with { Timeout = options.Timeout ?? _options.PdfTimeout };
        try
        {
            var size = await blobs.WriteAsync(job.Id, (file, ct) => submission.Json is { } json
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
