using System.Dynamic;

namespace AspNet.Core.ReportForge;

/// <summary>Names one result set of a stored procedure, in the order the procedure returns them.</summary>
public sealed record ResultSet
{
    private ResultSet(string name, bool singleRow)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        SingleRow = singleRow;
    }

    /// <summary>The model property that receives the rows.</summary>
    public string Name { get; }

    /// <summary>One object or null instead of a list.</summary>
    public bool SingleRow { get; }

    /// <summary>At most one row: the model property is that row, or null when there is none.</summary>
    public static ResultSet Single(string name) => new(name, singleRow: true);

    /// <summary>Any number of rows: the model property is always a list, also for none or one.</summary>
    public static ResultSet List(string name) => new(name, singleRow: false);
}

/// <summary>
/// Runs stored procedures on the application's <c>DbContext</c>, inside its current transaction if there is one,
/// and shapes the rows into a report model. Database nulls become null; <c>date</c> columns become <see cref="DateOnly"/>; a repeated column name gets
/// <c>_1</c>, <c>_2</c>; a column without a name is called <c>Column</c> and its position.
/// </summary>
public interface IStoredProcedureExecutor
{
    /// <summary>
    /// Without <paramref name="resultSets"/> the procedure must return one result set, and the model has
    /// <c>Rows</c> and <c>RowCount</c>. Otherwise it has one property for each named result set.
    /// </summary>
    /// <param name="procedure">The procedure's name, for example <c>dbo.usp_GetInvoiceReport</c>.</param>
    /// <param name="parameters">
    /// An object whose properties are the parameters, a dictionary, or null. Names need no '@'. A value that is a
    /// <see cref="System.Data.Common.DbParameter"/> is used as it is.
    /// </param>
    /// <param name="resultSets">What the procedure returns.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <exception cref="ReportDataException">The result does not have the declared shape.</exception>
    Task<ExpandoObject> ExecuteAsync(string procedure, object? parameters = null,
        IReadOnlyList<ResultSet>? resultSets = null, CancellationToken cancellationToken = default);

    /// <summary>The procedure named in the report's <c>.sp.json</c>, or null if it has none. Never taken from a tenant folder.</summary>
    /// <exception cref="ReportDataException">The file is not a valid description.</exception>
    Task<ReportProcedure?> FindReportProcedureAsync(string reportPath, CancellationToken cancellationToken = default);

    /// <summary>The same model as a JSON document, with column names as the database returns them.</summary>
    Task<string> ExecuteJsonAsync(string procedure, object? parameters = null,
        IReadOnlyList<ResultSet>? resultSets = null, CancellationToken cancellationToken = default);
}

/// <summary>A procedure's result, or a report's <c>.sp.json</c>, is not what it should be.</summary>
public sealed class ReportDataException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ReportDataException(string message, Exception? innerException = null) : base(message, innerException) { }
}
