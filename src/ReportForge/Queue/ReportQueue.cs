using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading.Channels;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Queue;

internal sealed record QueuedReport(ReportJob Job, ReportJobSubmission Submission);

internal sealed class ReportQueue(
    IReportJobStore jobs, IReportBlobStore blobs, IOptions<ReportQueueOptions> settings) : IReportQueue, IDisposable
{
    private readonly ReportQueueOptions _options = settings.Value;
    private readonly Channel<QueuedReport> _channel =
        Channel.CreateBounded<QueuedReport>(new BoundedChannelOptions(settings.Value.Capacity));
    private readonly SemaphoreSlim _admission = new(1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource> _changes = new(StringComparer.Ordinal);

    public ChannelReader<QueuedReport> Reader => _channel.Reader;

    /// <summary>Jobs created before this belong to an earlier run.</summary>
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;

    public async Task<ReportJob> EnqueueAsync(ReportJobSubmission submission, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(submission);
        ArgumentException.ThrowIfNullOrWhiteSpace(submission.ReportPath);
        if (submission.Model is not null && submission.Json is not null)
            throw new ArgumentException("Set at most one of Model and Json.", nameof(submission));

        // One at a time, so that parallel requests cannot all pass the same limit check.
        await _admission.WaitAsync(cancellationToken);
        try
        {
            if (submission.Owner is { } owner)
            {
                var own = (await jobs.ListAsync(cancellationToken)).Where(j => j.Owner == owner).ToList();
                if (own.Count(j => !j.IsFinished) >= _options.MaxPendingJobsPerOwner)
                    throw new ReportQueueFullException("You have too many reports waiting. Try again when they finish.");
                if (own.Count >= _options.MaxStoredJobsPerOwner)
                    throw new ReportQueueFullException("You have too many stored reports. Delete some, or wait until they expire.");
            }

            var job = new ReportJob(RandomNumberGenerator.GetHexString(32, lowercase: true),
                submission.ReportPath, submission.Owner, ReportJobState.Queued, DateTimeOffset.UtcNow);
            await jobs.SaveAsync(job, cancellationToken);
            if (_channel.Writer.TryWrite(new QueuedReport(job, submission))) return job;

            await jobs.RemoveAsync(job.Id, cancellationToken);
            throw new ReportQueueFullException("The report queue is full. Try again later.");
        }
        finally
        {
            _admission.Release();
        }
    }

    public Task<ReportJob?> FindAsync(string jobId, CancellationToken cancellationToken = default) =>
        jobs.FindAsync(jobId, cancellationToken);

    public async IAsyncEnumerable<ReportJob> WatchAsync(
        string jobId, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ReportJobState? last = null;
        while (true)
        {
            // Taken before reading, so a change in between is not missed.
            var changed = _changes.GetOrAdd(jobId, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            var job = await jobs.FindAsync(jobId, cancellationToken);
            // Removing a signal without setting it would strand another watcher that is waiting on it.
            if ((job is null || job.IsFinished) && _changes.TryRemove(jobId, out var stale)) stale.TrySetResult();
            if (job is null) yield break;
            if (job.State != last)
            {
                last = job.State;
                yield return job;
            }
            if (job.IsFinished) yield break;
            await changed.WaitAsync(cancellationToken);
        }
    }

    public async Task<Stream?> OpenResultAsync(string jobId, CancellationToken cancellationToken = default) =>
        await jobs.FindAsync(jobId, cancellationToken) is { State: ReportJobState.Completed } job
            ? await blobs.OpenReadAsync(job.Id, cancellationToken)
            : null;

    public async Task<bool> DeleteAsync(string jobId, CancellationToken cancellationToken = default)
    {
        if (await jobs.FindAsync(jobId, cancellationToken) is not { IsFinished: true } job) return false;
        await RemoveAsync(job, cancellationToken);
        return true;
    }

    /// <summary>Saves a new state and wakes whoever is watching.</summary>
    public async Task UpdateAsync(ReportJob job)
    {
        // Not cancellable: a finished job must be recorded even while the application is stopping.
        await jobs.SaveAsync(job);
        if (_changes.TryRemove(job.Id, out var changed)) changed.TrySetResult();
    }

    public async Task RemoveAsync(ReportJob job, CancellationToken cancellationToken)
    {
        // The file first: if that fails, the record remains and the next pass tries again.
        await blobs.DeleteAsync(job.Id, cancellationToken);
        await jobs.RemoveAsync(job.Id, cancellationToken);
        if (_changes.TryRemove(job.Id, out var changed)) changed.TrySetResult();
    }

    public void Complete() => _channel.Writer.TryComplete();

    public void Dispose() => _admission.Dispose();
}
