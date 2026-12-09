using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AspNet.Core.ReportForge.Data;

/// <summary>The studio's <b>Run SP</b>. Only the procedure named by the report can be run.</summary>
internal sealed class SpPreviewHandler<TContext>(
    TContext db, IStoredProcedureExecutor executor, IReportEngine engine, bool enabled, ILogger logger) : ISpPreviewHandler
    where TContext : DbContext
{
    private const string SqlServerProvider = "Microsoft.EntityFrameworkCore.SqlServer";

    public bool Enabled => enabled;

    /// <summary>
    /// Whether rolling back failed because the procedure had already ended the transaction: a database error, or an
    /// <see cref="InvalidOperationException"/> that says the transaction is gone. Anything else is a different fault.
    /// </summary>
    internal static bool EndedByProcedure(Exception exception) =>
        exception is DbException
        || (exception is InvalidOperationException && exception.Message.Contains("transaction", StringComparison.OrdinalIgnoreCase));

    public async Task<SpPreview?> DescribeAsync(string reportPath, CancellationToken cancellationToken = default)
    {
        if (await executor.FindReportProcedureAsync(reportPath, cancellationToken) is not { } procedure) return null;

        var parameters = procedure.SampleParameters is { } sample ? JsonSerializer.Serialize(sample, ReadableJson.Compact) : "{}";
        return new SpPreview(procedure.Name, parameters);
    }

    public async Task<string> RunAsync(string reportPath, string? parametersJson, CancellationToken cancellationToken = default)
    {
        if (!enabled) throw new InvalidOperationException("Running procedures from the studio is turned off.");
        var procedure = await executor.FindReportProcedureAsync(reportPath, cancellationToken)
            ?? throw new ReportDataException($"'{reportPath}' has no procedure.");

        object? parameters = procedure.SampleParameters;
        if (!string.IsNullOrWhiteSpace(parametersJson))
        {
            try
            {
                using var document = JsonDocument.Parse(parametersJson);
                parameters = ProcedureParameters.FromJson(document.RootElement);
            }
            catch (JsonException ex)
            {
                throw new ReportDataException($"The parameters are not valid JSON: {ex.Message}", ex);
            }
        }

        var strategy = db.Database.CreateExecutionStrategy();
        (object? Model, string Json) data;
        try
        {
            data = await strategy.ExecuteAsync<(object? Model, string Json)>(async () =>
            {
                // A preview must not change data. This undoes ordinary changes. A COMMIT inside the procedure would
                // end that transaction for good, so on SQL Server another one is opened inside it: a single COMMIT of
                // the procedure then only closes the inner one. It cannot undo effects outside the database, and a
                // procedure that commits more than once, or until @@TRANCOUNT is 0, still can.
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                try
                {
                    if (db.Database.ProviderName == SqlServerProvider)
                        await db.Database.ExecuteSqlRawAsync("BEGIN TRANSACTION", cancellationToken);
                    var model = await executor.ExecuteAsync(procedure.Name, parameters, procedure.ResultSets, cancellationToken);
                    return (model, JsonSerializer.Serialize(model, ReadableJson.Indented));
                }
                finally
                {
                    try
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                    }
                    catch (Exception ex) when (EndedByProcedure(ex))
                    {
                        logger.LogWarning(ex, "{Procedure} ended the preview transaction itself; its changes may remain.", procedure.Name);
                    }
                }
            });
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested && ex is DbException or InvalidOperationException)
        {
            // The database or its driver reports a cancelled command as an error of its own.
            throw new OperationCanceledException("The preview was cancelled.", ex, cancellationToken);
        }

        await CheckModelAsync(reportPath, data.Model, cancellationToken);
        return data.Json;
    }

    // The preview draws from the JSON, which fills a model leniently. The application passes the data itself, which
    // must fill it completely, so try that too and report what the application would meet.
    private async Task CheckModelAsync(string reportPath, object? model, CancellationToken cancellationToken)
    {
        try
        {
            await engine.RenderHtmlAsync(reportPath, model, cancellationToken: cancellationToken);
        }
        catch (Exception ex) when (ex is not (ReportModelException or OperationCanceledException))
        {
            // Not about the data's shape; the preview itself will show it.
            logger.LogWarning(ex, "{Report} did not render with the procedure's data, so its fit to the model could not be checked.", reportPath);
        }
    }
}
