using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using AspNet.Core.ReportForge.Queue;

namespace AspNet.Core.ReportForge.IntegrationTests;

/// <summary>A job store that cannot be written to once, just as the job starts.</summary>
internal sealed class FailsOnceStore : IReportJobStore
{
    private readonly ConcurrentDictionary<string, ReportJob> _jobs = new();
    private int _failures;

    public Task SaveAsync(ReportJob job, CancellationToken cancellationToken = default)
    {
        if (job.State == ReportJobState.Running && Interlocked.Increment(ref _failures) == 1)
            return Task.FromException(new IOException("the store is away"));
        _jobs[job.Id] = job;
        return Task.CompletedTask;
    }

    public Task<ReportJob?> FindAsync(string jobId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_jobs.GetValueOrDefault(jobId));

    public Task<IReadOnlyList<ReportJob>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ReportJob>>([.. _jobs.Values]);

    public Task RemoveAsync(string jobId, CancellationToken cancellationToken = default)
    {
        _jobs.TryRemove(jobId, out _);
        return Task.CompletedTask;
    }
}

/// <summary>Never accepts anything further about the first job.</summary>
internal sealed class RefusesOneJobStore : IReportJobStore
{
    private readonly ConcurrentDictionary<string, ReportJob> _jobs = new();
    private string? _refused;

    public Task SaveAsync(ReportJob job, CancellationToken cancellationToken = default)
    {
        if (job.State != ReportJobState.Queued && Interlocked.CompareExchange(ref _refused, job.Id, null) is var first
            && (first ?? job.Id) == job.Id)
            return Task.FromException(new IOException("that record is damaged"));
        _jobs[job.Id] = job;
        return Task.CompletedTask;
    }

    public Task<ReportJob?> FindAsync(string jobId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_jobs.GetValueOrDefault(jobId));

    public Task<IReadOnlyList<ReportJob>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ReportJob>>([.. _jobs.Values]);

    public Task RemoveAsync(string jobId, CancellationToken cancellationToken = default)
    {
        _jobs.TryRemove(jobId, out _);
        return Task.CompletedTask;
    }
}

public sealed class QueueStorageTests
{
    [Fact]
    public async Task One_job_the_store_keeps_refusing_does_not_stop_the_cleaning()
    {
        var store = new RefusesOneJobStore();
        await using var app = await QueueApp.StartAsync(o => o.Retention = TimeSpan.FromSeconds(1), store: store);
        await app.EnqueueId(); // refused
        await Task.Delay(500);
        app.Converter.Release();
        var id = await app.EnqueueId();
        await app.Finished(id);

        for (var i = 0; i < 80 && await store.FindAsync(id) is not null; i++) await Task.Delay(100);

        Assert.Null(await store.FindAsync(id));
    }

    [Fact]
    public async Task A_job_the_store_keeps_refusing_is_given_up_on_instead_of_retried_for_ever()
    {
        await using var app = await QueueApp.StartAsync(o => o.Retention = TimeSpan.FromMilliseconds(400), store: new RefusesOneJobStore());
        var worker = app.Services.GetServices<IHostedService>().OfType<ReportBackgroundWorker>().Single();

        await app.EnqueueId(); // refused
        for (var i = 0; i < 50 && worker.UnrecordedCount == 0; i++) await Task.Delay(100);
        Assert.Equal(1, worker.UnrecordedCount);

        for (var i = 0; i < 100 && worker.UnrecordedCount > 0; i++) await Task.Delay(100);
        Assert.Equal(0, worker.UnrecordedCount);
    }

    [Fact]
    public async Task A_request_size_limit_that_is_not_positive_stops_the_application_starting()
    {
        await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(
            () => QueueApp.StartAsync(o => o.MaxRequestModelLength = 0));
    }

    [Fact]
    public void The_queue_full_error_is_a_report_error() =>
        Assert.IsAssignableFrom<ReportException>(new ReportQueueFullException("full"));

    [Fact]
    public async Task A_job_the_store_could_not_record_does_not_stay_queued()
    {
        await using var app = await QueueApp.StartAsync(o => o.Retention = TimeSpan.FromSeconds(8), store: new FailsOnceStore());

        var id = await app.EnqueueId();

        Assert.Equal(ReportJobState.Failed, (await app.Finished(id)).State);
    }

    [Fact]
    public async Task Cleaning_leaves_a_file_that_is_still_being_written()
    {
        var folder = Directory.CreateTempSubdirectory("reportforge-blob-");
        var store = new FileReportBlobStore(folder.FullName);
        var name = new string('a', 32);
        var started = new TaskCompletionSource();
        var finish = new TaskCompletionSource();

        var writing = store.WriteAsync(name, async (file, _) =>
        {
            started.SetResult();
            await finish.Task;
            await file.WriteAsync("%PDF"u8.ToArray());
        });
        await started.Task;
        // As if the report had taken longer than the retention before producing anything.
        await store.DeleteExpiredAsync(DateTimeOffset.UtcNow.AddHours(1));
        finish.SetResult();

        Assert.Equal(4, await writing);
        folder.Delete(recursive: true);
    }
}
