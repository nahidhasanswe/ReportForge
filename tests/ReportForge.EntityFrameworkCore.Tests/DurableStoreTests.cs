using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AspNet.Core.ReportForge.EntityFrameworkCore.Tests;

public sealed class DurableStoreTests(SqlDatabase database) : IClassFixture<SqlDatabase>, IAsyncLifetime
{
    private ServiceProvider _services = null!;
    private IDurableReportJobStore Store => (IDurableReportJobStore)_services.GetRequiredService<IReportJobStore>();

    public async Task InitializeAsync()
    {
        if (SqlServerFactAttribute.Server is null) return;
        _services = await JobDbSetup.StartAsync(database.ConnectionString);
    }

    public async Task DisposeAsync()
    {
        if (_services is not null) await _services.DisposeAsync();
    }

    /// <summary>What the worker does: look at the expired jobs, then requeue those.</summary>
    private async Task<IReadOnlyList<string>> RequeueAsync(int maxAttempts) =>
        await Store.RequeueExpiredAsync(await Store.ListExpiredAsync(), maxAttempts);

    private static readonly TimeSpan Long = TimeSpan.FromMinutes(5);

    private async Task<ReportJob> QueueAsync(string json = "{\"Name\":\"x\"}", DateTimeOffset? at = null)
    {
        var job = new ReportJob(Guid.NewGuid().ToString("N"), "Hello.cshtml", "alice", ReportJobState.Queued,
            at ?? DateTimeOffset.UtcNow);
        await Store.EnqueueAsync(job, new ReportJobPayload(json, null));
        return job;
    }

    private async Task<int> PayloadCountAsync(string id)
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JobDb>();
        return Convert.ToInt32(await ScalarAsync(db, $"SELECT COUNT(*) FROM dbo.ReportJobPayloads WHERE JobId = '{id}'"));
    }

    private async Task<int> AttemptsAsync(string id)
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JobDb>();
        return Convert.ToInt32(await ScalarAsync(db, $"SELECT Attempts FROM dbo.ReportJobs WHERE Id = '{id}'"));
    }

    private static async Task<object?> ScalarAsync(DbContext db, string sql)
    {
        var connection = db.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }

    [SqlServerFact]
    public async Task A_job_keeps_its_format_through_the_queue()
    {
        var job = new ReportJob(Guid.NewGuid().ToString("N"), "Orders.xlsx", "alice", ReportJobState.Queued, DateTimeOffset.UtcNow)
        { Format = ReportFormat.Excel };
        await Store.EnqueueAsync(job, new ReportJobPayload("{}", null));

        var claimed = await Store.ClaimNextAsync("w1", Long);
        Assert.Equal(ReportFormat.Excel, claimed!.Job.Format);
        Assert.Equal(ReportFormat.Excel, (await Store.FindAsync(job.Id))!.Format);
        Assert.Equal(ReportFormat.Excel, (await Store.ListAsync()).Single(j => j.Id == job.Id).Format);
    }

    [SqlServerFact]
    public async Task A_row_written_before_the_format_column_existed_reads_as_PDF()
    {
        // Such a row is what an older version left: no value for Format, so the column's default applies.
        var id = Guid.NewGuid().ToString("N");
        await using (var scope = _services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JobDb>();
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO dbo.ReportJobs (Id, ReportPath, Owner, State, CreatedAt, Attempts) VALUES ({id}, 'Old.cshtml', 'alice', 2, SYSDATETIMEOFFSET(), 0)");
        }

        Assert.Equal(ReportFormat.Pdf, (await Store.FindAsync(id))!.Format);
    }

    [SqlServerFact]
    public async Task The_oldest_waiting_job_is_taken_with_its_data_and_only_once()
    {
        var newer = await QueueAsync(at: DateTimeOffset.UtcNow.AddMinutes(-1));
        var older = await QueueAsync("{\"Name\":\"older\"}", DateTimeOffset.UtcNow.AddMinutes(-10));

        var claimed = await Store.ClaimNextAsync("w1", Long);

        Assert.Equal(older.Id, claimed!.Job.Id);
        Assert.Equal(ReportJobState.Running, claimed.Job.State);
        Assert.Equal(1, claimed.Attempts);
        Assert.Equal("{\"Name\":\"older\"}", claimed.Payload.Json);
        Assert.Equal(newer.Id, (await Store.ClaimNextAsync("w2", Long))!.Job.Id);
        Assert.Null(await Store.ClaimNextAsync("w3", Long));
    }

    [SqlServerFact]
    public async Task Parallel_workers_never_take_the_same_job()
    {
        var ids = new HashSet<string>();
        for (var i = 0; i < 30; i++) ids.Add((await QueueAsync()).Id);
        var taken = new ConcurrentBag<string>();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(w => Task.Run(async () =>
        {
            while (await Store.ClaimNextAsync($"worker-{w}", Long) is { } claimed) taken.Add(claimed.Job.Id);
        })));

        Assert.Equal(30, taken.Count);
        Assert.Equal(ids, taken.ToHashSet());
    }

    [SqlServerFact]
    public async Task Only_the_worker_holding_the_job_can_complete_it_and_the_data_goes_with_it()
    {
        var job = await QueueAsync();
        await Store.ClaimNextAsync("w1", Long);

        Assert.False(await Store.CompleteAsync(job.Id, "someone-else", 10));
        Assert.Equal(1, await PayloadCountAsync(job.Id));
        Assert.True(await Store.CompleteAsync(job.Id, "w1", 10));

        var done = await Store.FindAsync(job.Id);
        Assert.Equal(ReportJobState.Completed, done!.State);
        Assert.Equal(10, done.Size);
        Assert.NotNull(done.FinishedAt);
        Assert.Equal(0, await PayloadCountAsync(job.Id));
        Assert.False(await Store.CompleteAsync(job.Id, "w1", 10)); // not twice
    }

    [SqlServerFact]
    public async Task A_failure_is_recorded_and_the_data_goes()
    {
        var job = await QueueAsync();
        await Store.ClaimNextAsync("w1", Long);

        Assert.True(await Store.FailAsync(job.Id, "w1", "boom"));

        var failed = await Store.FindAsync(job.Id);
        Assert.Equal(ReportJobState.Failed, failed!.State);
        Assert.Equal("boom", failed.Error);
        Assert.Equal(0, await PayloadCountAsync(job.Id));
    }

    [SqlServerFact]
    public async Task A_released_job_waits_again_without_using_up_an_attempt()
    {
        var job = await QueueAsync();
        await Store.ClaimNextAsync("w1", Long);

        Assert.False(await Store.ReleaseAsync(job.Id, "someone-else"));
        Assert.True(await Store.ReleaseAsync(job.Id, "w1"));

        Assert.Equal(ReportJobState.Queued, (await Store.FindAsync(job.Id))!.State);
        Assert.Equal(0, await AttemptsAsync(job.Id));
        var again = await Store.ClaimNextAsync("w2", Long);
        Assert.Equal(job.Id, again!.Job.Id);
        Assert.Equal(1, again.Attempts);
    }

    [SqlServerFact]
    public async Task A_job_whose_worker_vanished_is_queued_again_once_the_lease_runs_out()
    {
        var job = await QueueAsync();
        // A lease long enough that a slow machine does not use it up before the first check.
        await Store.ClaimNextAsync("ghost", TimeSpan.FromMilliseconds(1500));

        Assert.Empty(await RequeueAsync(5));
        await Task.Delay(2200);
        Assert.Equal([job.Id], await RequeueAsync(5));

        Assert.Equal(ReportJobState.Queued, (await Store.FindAsync(job.Id))!.State);
        Assert.Equal(1, await PayloadCountAsync(job.Id)); // still needed
        Assert.Equal(2, (await Store.ClaimNextAsync("w2", Long))!.Attempts);
    }

    [SqlServerFact]
    public async Task Only_the_jobs_named_are_requeued_and_a_job_that_is_not_expired_is_left_alone()
    {
        var named = await QueueAsync();
        var other = await QueueAsync(at: DateTimeOffset.UtcNow.AddMinutes(1));
        var live = await QueueAsync(at: DateTimeOffset.UtcNow.AddMinutes(2));
        await Store.ClaimNextAsync("a", TimeSpan.FromMilliseconds(100));
        await Store.ClaimNextAsync("b", TimeSpan.FromMilliseconds(100));
        await Store.ClaimNextAsync("c", Long);
        await Task.Delay(300);

        Assert.Equal([named.Id], await Store.RequeueExpiredAsync([named.Id, live.Id], 5));

        Assert.Equal(ReportJobState.Running, (await Store.FindAsync(other.Id))!.State); // expired, but not named
        Assert.Equal(ReportJobState.Running, (await Store.FindAsync(live.Id))!.State);  // named, but not expired
        Assert.Empty(await Store.RequeueExpiredAsync([], 5));
    }

    [SqlServerFact]
    public async Task A_renewed_lease_is_not_taken_away()
    {
        var job = await QueueAsync();
        await Store.ClaimNextAsync("w1", TimeSpan.FromMilliseconds(300));

        Assert.True(await Store.RenewLeaseAsync(job.Id, "w1", Long));
        Assert.False(await Store.RenewLeaseAsync(job.Id, "someone-else", Long));
        await Task.Delay(600);

        Assert.Empty(await RequeueAsync(5));
        Assert.Equal(ReportJobState.Running, (await Store.FindAsync(job.Id))!.State);
    }

    [SqlServerFact]
    public async Task A_job_that_keeps_losing_its_worker_fails_after_the_attempts_run_out()
    {
        var job = await QueueAsync();
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            Assert.Equal(attempt, (await Store.ClaimNextAsync($"ghost-{attempt}", TimeSpan.FromMilliseconds(100)))!.Attempts);
            await Task.Delay(500);
            Assert.Equal([job.Id], await RequeueAsync(2));
        }

        var failed = await Store.FindAsync(job.Id);
        Assert.Equal(ReportJobState.Failed, failed!.State);
        Assert.Contains("2 times", failed.Error);
        Assert.Equal(0, await PayloadCountAsync(job.Id));
        Assert.Null(await Store.ClaimNextAsync("w", Long));
    }

    [SqlServerFact]
    public async Task A_worker_that_lost_its_job_cannot_overwrite_the_one_who_has_it_now()
    {
        var job = await QueueAsync();
        await Store.ClaimNextAsync("slow", TimeSpan.FromMilliseconds(100));
        await Task.Delay(300);
        await RequeueAsync(5);
        await Store.ClaimNextAsync("fast", Long);

        Assert.False(await Store.CompleteAsync(job.Id, "slow", 1));
        Assert.False(await Store.FailAsync(job.Id, "slow", "late"));
        Assert.False(await Store.ReleaseAsync(job.Id, "slow"));
        Assert.True(await Store.CompleteAsync(job.Id, "fast", 2));

        Assert.Equal(2, (await Store.FindAsync(job.Id))!.Size);
    }

    [SqlServerFact]
    public async Task Removing_a_job_removes_its_data_and_counting_sees_only_waiting_jobs()
    {
        var before = await Store.CountQueuedAsync();
        var waiting = await QueueAsync();
        var running = await QueueAsync(at: DateTimeOffset.UtcNow.AddDays(1));
        Assert.Equal(before + 2, await Store.CountQueuedAsync());
        await Store.ClaimNextAsync("w1", Long); // takes the older: `waiting`

        Assert.Equal(before + 1, await Store.CountQueuedAsync());
        await Store.RemoveAsync(waiting.Id);

        Assert.Equal(0, await PayloadCountAsync(waiting.Id));
        Assert.Equal(1, await PayloadCountAsync(running.Id));
    }
}
