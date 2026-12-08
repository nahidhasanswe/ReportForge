using System.Collections.Concurrent;

namespace AspNet.Core.ReportForge.IntegrationTests;

/// <summary>A job store whose second listing times out, as a database or cloud store might.</summary>
internal sealed class FlakyStore : IReportJobStore
{
    private readonly ConcurrentDictionary<string, ReportJob> _jobs = new();
    private int _listings;

    public Task SaveAsync(ReportJob job, CancellationToken cancellationToken = default)
    {
        _jobs[job.Id] = job;
        return Task.CompletedTask;
    }

    public Task<ReportJob?> FindAsync(string jobId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_jobs.GetValueOrDefault(jobId));

    public Task<IReadOnlyList<ReportJob>> ListAsync(CancellationToken cancellationToken = default) =>
        Interlocked.Increment(ref _listings) == 3
            ? Task.FromException<IReadOnlyList<ReportJob>>(new TaskCanceledException("the store timed out"))
            : Task.FromResult<IReadOnlyList<ReportJob>>([.. _jobs.Values]);

    public Task RemoveAsync(string jobId, CancellationToken cancellationToken = default)
    {
        _jobs.TryRemove(jobId, out _);
        return Task.CompletedTask;
    }
}

public sealed class QueueCleanupTests
{
    [Fact]
    public async Task One_timeout_of_the_store_does_not_end_the_cleanup()
    {
        var store = new FlakyStore();
        await using var app = await QueueApp.StartAsync(o => o.Retention = TimeSpan.FromSeconds(1), store: store);
        await Task.Delay(1000); // past the failing listing
        app.Converter.Release();
        var id = await app.EnqueueId();
        await app.Finished(id);

        for (var i = 0; i < 100 && await store.FindAsync(id) is not null; i++) await Task.Delay(100);

        Assert.Null(await store.FindAsync(id));
    }
}
