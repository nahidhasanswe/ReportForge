using System.Data.Common;
using System.Dynamic;

namespace AspNet.Core.ReportForge.Data;

/// <summary>Shapes what a reader returns into the model described by <see cref="IStoredProcedureExecutor"/>.</summary>
internal static class DbDataReaderMapper
{
    public static async Task<ExpandoObject> ReadAsync(
        DbDataReader reader, string procedure, IReadOnlyList<ResultSet> resultSets, CancellationToken cancellationToken,
        int? maxRowsPerSet = null)
    {
        var model = new ExpandoObject();
        IDictionary<string, object?> properties = model;
        var sets = new List<List<ExpandoObject>>();

        // Read to the very end: SQL Server reports errors raised after a result set only when reaching them.
        do
        {
            if (reader.FieldCount == 0) continue;
            sets.Add(await RowsAsync(reader, procedure, cancellationToken, maxRowsPerSet));
        }
        while (await reader.NextResultAsync(cancellationToken));

        if (resultSets.Count == 0)
        {
            if (sets.Count > 1)
                throw new ReportDataException(
                    $"{procedure} returned {sets.Count} result sets. Name each of them, so that none is dropped.");
            var rows = sets.Count == 0 ? [] : sets[0];
            properties["Rows"] = rows;
            properties["RowCount"] = rows.Count;
            return model;
        }

        if (sets.Count != resultSets.Count)
            throw new ReportDataException(
                $"{procedure} returned {sets.Count} result set(s), but {resultSets.Count} are declared: " +
                $"{string.Join(", ", resultSets.Select(r => r.Name))}.");

        foreach (var (declared, rows) in resultSets.Zip(sets))
        {
            if (declared.SingleRow && rows.Count > 1)
                throw new ReportDataException($"{procedure}: '{declared.Name}' is declared as one row but has {rows.Count}.");
            if (!properties.TryAdd(declared.Name, declared.SingleRow ? rows.FirstOrDefault() : rows))
                throw new ReportDataException($"{procedure}: the name '{declared.Name}' is declared twice.");
        }
        return model;
    }

    private static async Task<List<ExpandoObject>> RowsAsync(
        DbDataReader reader, string procedure, CancellationToken cancellationToken, int? maxRows)
    {
        var names = Names(reader);
        var rows = new List<ExpandoObject>();
        while (await reader.ReadAsync(cancellationToken))
        {
            // One past the limit proves it is exceeded; the rest is never read into memory.
            if (rows.Count >= maxRows) throw new ReportLimitExceededException("MaxRows", (long)maxRows.Value + 1, maxRows.Value);
            var row = new ExpandoObject();
            IDictionary<string, object?> values = row;
            for (var i = 0; i < names.Length; i++)
                values[names[i]] = await reader.IsDBNullAsync(i, cancellationToken) ? null : Value(reader, i, names[i], procedure);
            rows.Add(row);
        }
        return rows;
    }

    // The provider returns a DateTime for a date column; keeping it a date lets it fill a DateOnly property.
    private static object Value(DbDataReader reader, int column, string name, string procedure)
    {
        object value;
        try
        {
            value = reader.GetValue(column);
        }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or NotSupportedException)
        {
            // SQL Server's geography, geometry and hierarchyid need Microsoft.SqlServer.Types, which the provider
            // does not bring along.
            throw new ReportDataException(
                $"{procedure}: column '{name}' ({reader.GetDataTypeName(column)}) cannot be read by the provider: {ex.Message} " +
                "Convert it in the procedure, for example with CAST(... AS nvarchar(max)) or .ToString().", ex);
        }
        return value is DateTime day && reader.GetDataTypeName(column).Equals("date", StringComparison.OrdinalIgnoreCase)
            ? DateOnly.FromDateTime(day)
            : value;
    }

    private static string[] Names(DbDataReader reader)
    {
        var columns = Enumerable.Range(0, reader.FieldCount)
            .Select(i => reader.GetName(i) is { Length: > 0 } name ? name : $"Column{i + 1}").ToArray();

        // A suffix must not collide with a column that really has that name.
        var taken = new HashSet<string>(columns, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < columns.Length; i++)
        {
            if (seen.Add(columns[i])) continue;
            var suffix = 1;
            string candidate;
            while (!taken.Add(candidate = $"{columns[i]}_{suffix}")) suffix++;
            columns[i] = candidate;
            seen.Add(candidate);
        }
        return columns;
    }
}
