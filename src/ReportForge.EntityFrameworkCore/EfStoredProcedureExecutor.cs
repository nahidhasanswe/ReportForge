using System.Data;
using System.Data.Common;
using System.Dynamic;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using AspNet.Core.ReportForge.Security;

namespace AspNet.Core.ReportForge.Data;

/// <summary>An executor that can stop reading a result set at a limit, so that a report cannot load more than it may render.</summary>
internal interface IRowLimitedProcedureExecutor
{
    Task<ExpandoObject> ExecuteAsync(string procedure, object? parameters, IReadOnlyList<ResultSet>? resultSets, int maxRowsPerSet,
        CancellationToken cancellationToken);
}

internal sealed class EfStoredProcedureExecutor<TContext>(TContext db, ReportPathResolver paths) : IStoredProcedureExecutor, IRowLimitedProcedureExecutor
    where TContext : DbContext
{
    /// <summary>
    /// Reads the reader and disposes it. When the read ends early (the row limit, an error, a cancel), <paramref name="cancel"/> runs
    /// first: SqlClient drains the rest of a result when a reader is disposed mid-result, so the database would keep producing rows
    /// nobody reads. A failing cancel is ignored; the original failure is what matters.
    /// </summary>
    internal static async Task<ExpandoObject> ReadAndDisposeAsync(DbDataReader reader, Action cancel, string procedure,
        IReadOnlyList<ResultSet> resultSets, int? maxRowsPerSet, CancellationToken cancellationToken)
    {
        try
        {
            return await DbDataReaderMapper.ReadAsync(reader, procedure, resultSets, cancellationToken, maxRowsPerSet);
        }
        catch
        {
            try { cancel(); } catch (Exception) { /* best effort */ }
            throw;
        }
        finally
        {
            await reader.DisposeAsync();
        }
    }

    public Task<ExpandoObject> ExecuteAsync(string procedure, object? parameters = null,
        IReadOnlyList<ResultSet>? resultSets = null, CancellationToken cancellationToken = default) =>
        ExecuteCoreAsync(procedure, parameters, resultSets, null, cancellationToken);

    public Task<ExpandoObject> ExecuteAsync(string procedure, object? parameters, IReadOnlyList<ResultSet>? resultSets,
        int maxRowsPerSet, CancellationToken cancellationToken) =>
        ExecuteCoreAsync(procedure, parameters, resultSets, maxRowsPerSet, cancellationToken);

    private async Task<ExpandoObject> ExecuteCoreAsync(string procedure, object? parameters,
        IReadOnlyList<ResultSet>? resultSets, int? maxRowsPerSet, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(procedure);

        // EF counts opens, so a connection the application already holds open stays open.
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandType = CommandType.StoredProcedure;
            command.CommandText = procedure;
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            if (db.Database.GetCommandTimeout() is { } timeout) command.CommandTimeout = timeout;

            try
            {
                ProcedureParameters.Add(command, parameters);
                var reader = await command.ExecuteReaderAsync(cancellationToken);
                return await ReadAndDisposeAsync(reader, command.Cancel, procedure, resultSets ?? [], maxRowsPerSet, cancellationToken);
            }
            catch (Exception ex) when (cancellationToken.IsCancellationRequested && ex is DbException or InvalidOperationException)
            {
                // The database or its driver reports a cancelled command as an error of its own ("a severe error occurred").
                throw new OperationCanceledException($"{procedure} was cancelled.", ex, cancellationToken);
            }
            finally
            {
                // A DbParameter supplied by the caller may be used again, also after a failure part-way through.
                command.Parameters.Clear();
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    public async Task<ReportProcedure?> FindReportProcedureAsync(string reportPath, CancellationToken cancellationToken = default)
    {
        var report = paths.Resolve(reportPath);
        if (Tenants.Contains(report) || !ReportProcedure.HasExtension(report))
            throw new ReportPathException($"'{reportPath}' is not a report.");

        var relative = paths.Resolve(ReportProcedure.PathOf(report));
        var file = Path.Combine(paths.Root, relative);
        return File.Exists(file)
            ? ReportProcedure.Parse(await File.ReadAllTextAsync(file, cancellationToken), relative)
            : null;
    }

    public async Task<string> ExecuteJsonAsync(string procedure, object? parameters = null,
        IReadOnlyList<ResultSet>? resultSets = null, CancellationToken cancellationToken = default) =>
        JsonSerializer.Serialize(
            await ExecuteAsync(procedure, parameters, resultSets, cancellationToken), ReadableJson.Compact);
}
