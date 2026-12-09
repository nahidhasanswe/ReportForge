using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace AspNet.Core.ReportForge.EntityFrameworkCore.Tests;

public sealed class JobDb(DbContextOptions<JobDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyReportForgeJobs();
}

/// <summary>Creates the job tables from the library's own mapping, so a mapping that cannot be created fails here.</summary>
public static class JobDbSetup
{
    public static async Task<ServiceProvider> StartAsync(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddDbContext<JobDb>(o => o.UseSqlServer(connectionString));
        services.AddReportForgeEfCoreJobStore<JobDb>();
        var provider = services.BuildServiceProvider();

        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JobDb>();
        var creator = db.GetService<IRelationalDatabaseCreator>();
        // The database already has other tables, so HasTables cannot say whether these exist.
        try { await creator.CreateTablesAsync(); }
        catch (Microsoft.Data.SqlClient.SqlException) { /* created by another test of this class */ }
        await db.Database.ExecuteSqlRawAsync("DELETE FROM dbo.ReportJobs");
        return provider;
    }
}

public sealed class JobStoreTests(SqlDatabase database) : IClassFixture<SqlDatabase>, IAsyncLifetime
{
    private ServiceProvider _services = null!;
    private IReportJobStore Store => _services.GetRequiredService<IReportJobStore>();

    public async Task InitializeAsync()
    {
        if (SqlServerFactAttribute.Server is null) return;
        _services = await JobDbSetup.StartAsync(database.ConnectionString);
    }

    public async Task DisposeAsync()
    {
        if (_services is not null) await _services.DisposeAsync();
    }

    private static ReportJob NewJob(string? id = null, string? owner = "alice") => new(
        id ?? Guid.NewGuid().ToString("N"), "Invoice/Invoice.cshtml", owner, ReportJobState.Queued,
        new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero));

    [SqlServerFact]
    public async Task A_saved_job_reads_back_unchanged()
    {
        var job = NewJob() with { };
        await Store.SaveAsync(job);

        var found = await Store.FindAsync(job.Id);

        Assert.Equal(job, found);
    }

    [SqlServerFact]
    public async Task Saving_again_updates_the_record_through_to_completion()
    {
        var job = NewJob();
        await Store.SaveAsync(job);
        await Store.SaveAsync(job with { State = ReportJobState.Running });
        var finished = DateTimeOffset.UtcNow;
        await Store.SaveAsync(job with { State = ReportJobState.Completed, FinishedAt = finished, Size = 12345 });

        var found = await Store.FindAsync(job.Id);

        Assert.Equal(ReportJobState.Completed, found!.State);
        Assert.Equal(12345, found.Size);
        Assert.Equal(finished.ToUniversalTime(), found.FinishedAt!.Value.ToUniversalTime(), TimeSpan.FromMilliseconds(1));
        Assert.Single(await Store.ListAsync(), j => j.Id == job.Id);
    }

    [SqlServerFact]
    public async Task A_missing_job_is_null_and_removing_it_is_harmless()
    {
        Assert.Null(await Store.FindAsync(new string('a', 32)));
        await Store.RemoveAsync(new string('a', 32));
    }

    [SqlServerFact]
    public async Task Removing_a_job_deletes_only_that_job()
    {
        var keep = NewJob();
        var drop = NewJob();
        await Store.SaveAsync(keep);
        await Store.SaveAsync(drop);

        await Store.RemoveAsync(drop.Id);

        Assert.Null(await Store.FindAsync(drop.Id));
        Assert.NotNull(await Store.FindAsync(keep.Id));
    }

    [SqlServerFact]
    public async Task Listing_returns_jobs_oldest_first()
    {
        var older = NewJob() with { CreatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) };
        var newer = NewJob() with { CreatedAt = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero) };
        await Store.SaveAsync(newer);
        await Store.SaveAsync(older);

        var ids = (await Store.ListAsync()).Select(j => j.Id).ToList();

        Assert.True(ids.IndexOf(older.Id) < ids.IndexOf(newer.Id));
    }

    [SqlServerFact]
    public async Task A_long_error_is_shortened_instead_of_failing_the_save()
    {
        var job = NewJob() with { State = ReportJobState.Failed, Error = new string('x', 10_000) };

        await Store.SaveAsync(job);

        var error = (await Store.FindAsync(job.Id))!.Error!;
        Assert.Equal(2000, error.Length);
    }

    [SqlServerFact]
    public async Task Jobs_without_an_owner_are_kept()
    {
        var job = NewJob(owner: null);
        await Store.SaveAsync(job);

        Assert.Null((await Store.FindAsync(job.Id))!.Owner);
    }

    [SqlServerFact]
    public async Task Parallel_saves_of_one_new_job_leave_one_record()
    {
        var job = NewJob();

        await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
            Store.SaveAsync(job with { State = i % 2 == 0 ? ReportJobState.Queued : ReportJobState.Running })));

        Assert.Single(await Store.ListAsync(), j => j.Id == job.Id);
    }

    [SqlServerFact]
    public async Task Records_survive_a_restart()
    {
        var job = NewJob() with { State = ReportJobState.Completed, FinishedAt = DateTimeOffset.UtcNow, Size = 7 };
        await Store.SaveAsync(job);

        // A new application on the same database, as after a restart.
        var services = new ServiceCollection();
        services.AddDbContext<JobDb>(o => o.UseSqlServer(database.ConnectionString));
        services.AddReportForgeEfCoreJobStore<JobDb>();
        await using var second = services.BuildServiceProvider();

        var found = await second.GetRequiredService<IReportJobStore>().FindAsync(job.Id);

        Assert.Equal(ReportJobState.Completed, found!.State);
        Assert.Equal(7, found.Size);
    }
}
