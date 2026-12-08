using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using AspNet.Core.ReportForge.Data;

namespace AspNet.Core.ReportForge
{
    /// <summary>Writes the starting point of a <c>.sp.json</c> from a procedure's parameters. SQL Server only.</summary>
    public interface ISpSchemaInspector
    {
        /// <summary>
        /// Returns the JSON text. It is not saved: put it beside the report yourself, then add
        /// <c>resultSets</c> if the procedure returns more than one.
        /// </summary>
        /// <exception cref="ReportDataException">There is no such procedure.</exception>
        Task<string> ScaffoldAsync(string procedure, CancellationToken cancellationToken = default);
    }
}

namespace AspNet.Core.ReportForge.Data
{
    internal sealed class SpSchemaInspector<TContext>(TContext db) : ISpSchemaInspector
        where TContext : DbContext
    {
        private const string Query = """
            SELECT CASE WHEN OBJECT_ID(@name, 'P') IS NULL THEN 0 ELSE 1 END;
            SELECT p.name, TYPE_NAME(p.system_type_id), p.is_output
            FROM sys.parameters p
            WHERE p.object_id = OBJECT_ID(@name, 'P')
            ORDER BY p.parameter_id;
            """;

        public async Task<string> ScaffoldAsync(string procedure, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(procedure);
            if (db.Database.ProviderName?.EndsWith("SqlServer", StringComparison.Ordinal) != true)
                throw new NotSupportedException("Reading a procedure's parameters is implemented for SQL Server only.");

            var parameters = new Dictionary<string, object?>();
            await db.Database.OpenConnectionAsync(cancellationToken);
            try
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = Query;
                command.CommandType = CommandType.Text;
                command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
                ProcedureParameters.Add(command, new { name = procedure });

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                await reader.ReadAsync(cancellationToken);
                if (reader.GetInt32(0) == 0) throw new ReportDataException($"There is no stored procedure '{procedure}'.");

                await reader.NextResultAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    if (reader.GetBoolean(2)) continue; // output parameters are not supported
                    parameters[reader.GetString(0).TrimStart('@')] = Example(reader.GetString(1));
                }
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }

            return JsonSerializer.Serialize(
                new { storedProcedure = procedure, parameters }, new JsonSerializerOptions { WriteIndented = true });
        }

        private static object? Example(string sqlType) => sqlType.ToLowerInvariant() switch
        {
            "int" or "bigint" or "smallint" or "tinyint" or "decimal" or "numeric" or "money" or "smallmoney"
                or "float" or "real" => 0,
            "bit" => false,
            "date" => "2026-01-01",
            "datetime" or "datetime2" or "smalldatetime" => "2026-01-01T00:00:00",
            "datetimeoffset" => "2026-01-01T00:00:00+00:00",
            "time" => "00:00:00",
            "uniqueidentifier" => "00000000-0000-0000-0000-000000000000",
            "char" or "varchar" or "nchar" or "nvarchar" or "text" or "ntext" or "xml" => "",
            _ => null,
        };
    }
}
