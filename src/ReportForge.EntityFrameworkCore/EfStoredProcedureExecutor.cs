using System.Data;
using System.Dynamic;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using AspNet.Core.ReportForge.Security;

namespace AspNet.Core.ReportForge.Data;

internal sealed class EfStoredProcedureExecutor<TContext>(TContext db, ReportPathResolver paths) : IStoredProcedureExecutor
    where TContext : DbContext
{
    public async Task<ExpandoObject> ExecuteAsync(string procedure, object? parameters = null,
        IReadOnlyList<ResultSet>? resultSets = null, CancellationToken cancellationToken = default)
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
            ProcedureParameters.Add(command, parameters);

            try
            {
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                return await DbDataReaderMapper.ReadAsync(reader, procedure, resultSets ?? [], cancellationToken);
            }
            finally
            {
                // A DbParameter supplied by the caller may be used again.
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
        if (Tenants.Contains(report) || report.LastIndexOf('.') < 0)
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
