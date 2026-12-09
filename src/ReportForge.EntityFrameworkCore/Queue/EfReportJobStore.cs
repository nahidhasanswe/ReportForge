using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace AspNet.Core.ReportForge.Data;

/// <summary>
/// Keeps job records in a table of <typeparamref name="TContext"/>. A scope is opened for each call, because the
/// queue and its worker live for the whole application and a <see cref="DbContext"/> must not.
/// </summary>
/// <remarks>
/// The durable methods (taking jobs, leases) are written for SQL Server: they need an atomic "take the oldest
/// waiting row" and the database's own clock. The record methods work with any relational provider.
/// </remarks>
internal sealed class EfReportJobStore<TContext>(IServiceScopeFactory scopes) : IDurableReportJobStore
    where TContext : DbContext
{
    private const int Queued = (int)ReportJobState.Queued;
    private const int Running = (int)ReportJobState.Running;
    private const int Completed = (int)ReportJobState.Completed;
    private const int Failed = (int)ReportJobState.Failed;

    // ---- Records

    public async Task SaveAsync(ReportJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        var record = ReportJobRecord.From(job);

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        if (await UpdateAsync(db, record, cancellationToken) > 0) return;

        db.Set<ReportJobRecord>().Add(record);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another writer inserted the same job between our update and insert. Update theirs instead.
            db.ChangeTracker.Clear();
            if (await UpdateAsync(db, record, cancellationToken) == 0) throw;
        }
    }

    public async Task<ReportJob?> FindAsync(string jobId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var record = await db.Set<ReportJobRecord>().AsNoTracking()
            .FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
        return record?.ToJob();
    }

    public async Task<IReadOnlyList<ReportJob>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var records = await db.Set<ReportJobRecord>().AsNoTracking()
            .OrderBy(j => j.CreatedAt).ToListAsync(cancellationToken);
        return [.. records.Select(r => r.ToJob())];
    }

    public async Task RemoveAsync(string jobId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        // The payload goes with it (cascade).
        await db.Set<ReportJobRecord>().Where(j => j.Id == jobId).ExecuteDeleteAsync(cancellationToken);
    }

    private static Task<int> UpdateAsync(TContext db, ReportJobRecord record, CancellationToken cancellationToken) =>
        db.Set<ReportJobRecord>().Where(j => j.Id == record.Id).ExecuteUpdateAsync(s => s
            .SetProperty(j => j.ReportPath, record.ReportPath)
            .SetProperty(j => j.Owner, record.Owner)
            .SetProperty(j => j.State, record.State)
            .SetProperty(j => j.CreatedAt, record.CreatedAt)
            .SetProperty(j => j.FinishedAt, record.FinishedAt)
            .SetProperty(j => j.Size, record.Size)
            .SetProperty(j => j.Error, record.Error), cancellationToken);

    // ---- Durable jobs

    public async Task EnqueueAsync(ReportJob job, ReportJobPayload payload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(payload);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        db.Set<ReportJobRecord>().Add(ReportJobRecord.From(job));
        db.Set<ReportJobPayloadRecord>().Add(new ReportJobPayloadRecord
        {
            JobId = job.Id, Json = payload.Json, OptionsJson = payload.OptionsJson,
        });
        // One save is one transaction: the job exists with its data, or not at all.
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> CountQueuedAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        return await db.Set<ReportJobRecord>().CountAsync(j => j.State == ReportJobState.Queued, cancellationToken);
    }

    public async Task<ClaimedReportJob?> ClaimNextAsync(
        string workerId, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var jobs = Table<ReportJobRecord>(db);

        while (true)
        {
            // One statement, so two workers can never take the same job; rows another worker is taking are skipped.
            var taken = await QueryAsync(db, $"""
                WITH next AS (
                    SELECT TOP (1) * FROM {jobs} WITH (UPDLOCK, READPAST, ROWLOCK)
                    WHERE State = {Queued} ORDER BY CreatedAt, Id)
                UPDATE next SET State = {Running}, LeaseOwner = @worker, Attempts = Attempts + 1,
                    LeaseExpiresAt = DATEADD(MILLISECOND, @lease, SYSDATETIMEOFFSET())
                OUTPUT inserted.Id, inserted.Attempts;
                """, [("@worker", workerId), ("@lease", (int)lease.TotalMilliseconds)],
                row => (Id: row.GetString(0), Attempts: row.GetInt32(1)), cancellationToken);
            if (taken.Count == 0) return null;

            var (id, attempts) = taken[0];
            var record = await db.Set<ReportJobRecord>().AsNoTracking().FirstAsync(j => j.Id == id, cancellationToken);
            var payload = await db.Set<ReportJobPayloadRecord>().AsNoTracking()
                .FirstOrDefaultAsync(p => p.JobId == id, cancellationToken);
            if (payload is { Version: ReportJobPayloadRecord.CurrentVersion })
                return new ClaimedReportJob(record.ToJob(), new ReportJobPayload(payload.Json, payload.OptionsJson), attempts);

            // Running it without its data would produce the wrong report. Fail this one and take the next.
            await FailAsync(id, workerId, "The data needed to produce this report is missing or was stored by another version.",
                cancellationToken);
        }
    }

    public async Task<bool> RenewLeaseAsync(
        string jobId, string workerId, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        return await ScalarAsync(db, $"""
            UPDATE {Table<ReportJobRecord>(db)}
            SET LeaseExpiresAt = DATEADD(MILLISECOND, @lease, SYSDATETIMEOFFSET())
            WHERE Id = @id AND LeaseOwner = @worker AND State = {Running};
            SELECT @@ROWCOUNT;
            """, [("@id", jobId), ("@worker", workerId), ("@lease", (int)lease.TotalMilliseconds)], cancellationToken) > 0;
    }

    public async Task<bool> CompleteAsync(
        string jobId, string workerId, long size, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        return await ScalarAsync(db, $"""
            DECLARE @n int;
            UPDATE {Table<ReportJobRecord>(db)}
            SET State = {Completed}, FinishedAt = SYSDATETIMEOFFSET(), Size = @size, LeaseOwner = NULL, LeaseExpiresAt = NULL
            WHERE Id = @id AND LeaseOwner = @worker AND State = {Running};
            SET @n = @@ROWCOUNT;
            IF @n > 0 DELETE FROM {Table<ReportJobPayloadRecord>(db)} WHERE JobId = @id;
            SELECT @n;
            """, [("@id", jobId), ("@worker", workerId), ("@size", size)], cancellationToken) > 0;
    }

    public async Task<bool> FailAsync(
        string jobId, string workerId, string error, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        return await ScalarAsync(db, $"""
            DECLARE @n int;
            UPDATE {Table<ReportJobRecord>(db)}
            SET State = {Failed}, FinishedAt = SYSDATETIMEOFFSET(), Error = @error, LeaseOwner = NULL, LeaseExpiresAt = NULL
            WHERE Id = @id AND LeaseOwner = @worker AND State = {Running};
            SET @n = @@ROWCOUNT;
            IF @n > 0 DELETE FROM {Table<ReportJobPayloadRecord>(db)} WHERE JobId = @id;
            SELECT @n;
            """, [("@id", jobId), ("@worker", workerId), ("@error", ReportJobRecord.Truncate(error))], cancellationToken) > 0;
    }

    public async Task<bool> ReleaseAsync(string jobId, string workerId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        // The attempt is given back: a clean stop is not the job's fault, and must not use up its attempts.
        return await ScalarAsync(db, $"""
            UPDATE {Table<ReportJobRecord>(db)}
            SET State = {Queued}, LeaseOwner = NULL, LeaseExpiresAt = NULL,
                Attempts = CASE WHEN Attempts > 0 THEN Attempts - 1 ELSE 0 END
            WHERE Id = @id AND LeaseOwner = @worker AND State = {Running};
            SELECT @@ROWCOUNT;
            """, [("@id", jobId), ("@worker", workerId)], cancellationToken) > 0;
    }

    public async Task<IReadOnlyList<string>> ListExpiredAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        return await QueryAsync(db, $"""
            SELECT Id FROM {Table<ReportJobRecord>(db)}
            WHERE State = {Running} AND LeaseExpiresAt < SYSDATETIMEOFFSET();
            """, [], row => row.GetString(0), cancellationToken);
    }

    public async Task<bool> CompleteExpiredAsync(string jobId, long size, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        return await ScalarAsync(db, $"""
            DECLARE @n int;
            UPDATE {Table<ReportJobRecord>(db)}
            SET State = {Completed}, FinishedAt = SYSDATETIMEOFFSET(), Size = @size, LeaseOwner = NULL, LeaseExpiresAt = NULL
            WHERE Id = @id AND State = {Running} AND LeaseExpiresAt < SYSDATETIMEOFFSET();
            SET @n = @@ROWCOUNT;
            IF @n > 0 DELETE FROM {Table<ReportJobPayloadRecord>(db)} WHERE JobId = @id;
            SELECT @n;
            """, [("@id", jobId), ("@size", size)], cancellationToken) > 0;
    }

    public async Task<IReadOnlyList<string>> RequeueExpiredAsync(
        IReadOnlyCollection<string> jobIds, int maxAttempts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobIds);
        if (jobIds.Count == 0) return [];
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var error = $"The report could not be produced: the application stopped {maxAttempts} times while it was being printed.";
        return await QueryAsync(db, $"""
            DECLARE @changed TABLE (Id char(32), State int);
            UPDATE {Table<ReportJobRecord>(db)}
            SET State = CASE WHEN Attempts >= @max THEN {Failed} ELSE {Queued} END,
                FinishedAt = CASE WHEN Attempts >= @max THEN SYSDATETIMEOFFSET() ELSE FinishedAt END,
                Error = CASE WHEN Attempts >= @max THEN @error ELSE Error END,
                LeaseOwner = NULL, LeaseExpiresAt = NULL
            OUTPUT inserted.Id, inserted.State INTO @changed
            WHERE State = {Running} AND LeaseExpiresAt < SYSDATETIMEOFFSET()
                AND Id IN (SELECT value FROM STRING_SPLIT(@ids, ','));
            DELETE p FROM {Table<ReportJobPayloadRecord>(db)} p INNER JOIN @changed c ON c.Id = p.JobId WHERE c.State = {Failed};
            SELECT Id FROM @changed;
            """, [("@ids", string.Join(',', jobIds)), ("@max", maxAttempts), ("@error", error)], row => row.GetString(0), cancellationToken);
    }

    // ---- SQL

    private static string Table<TEntity>(TContext db)
    {
        if (db.Database.ProviderName != "Microsoft.EntityFrameworkCore.SqlServer")
            throw new NotSupportedException(
                "Jobs that outlive the application are supported on SQL Server only. Job records alone work with any relational provider.");
        var entity = db.Model.FindEntityType(typeof(TEntity)) ??
            throw new InvalidOperationException($"{typeof(TContext).Name} does not map the report job tables: call modelBuilder.ApplyReportForgeJobs().");
        var name = $"[{entity.GetTableName()!.Replace("]", "]]")}]";
        return entity.GetSchema() is { } schema ? $"[{schema.Replace("]", "]]")}].{name}" : name;
    }

    private static async Task<DbCommand> CommandAsync(
        TContext db, string sql, (string Name, object? Value)[] parameters, CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open) await connection.OpenAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }
        return command;
    }

    private static async Task<int> ScalarAsync(
        TContext db, string sql, (string, object?)[] parameters, CancellationToken cancellationToken)
    {
        await using var command = await CommandAsync(db, sql, parameters, cancellationToken);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
    }

    private static async Task<List<T>> QueryAsync<T>(
        TContext db, string sql, (string, object?)[] parameters, Func<DbDataReader, T> read, CancellationToken cancellationToken)
    {
        await using var command = await CommandAsync(db, sql, parameters, cancellationToken);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken)) rows.Add(read(reader));
        return rows;
    }
}
