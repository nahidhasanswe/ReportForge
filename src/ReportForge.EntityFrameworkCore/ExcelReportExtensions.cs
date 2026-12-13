using System.Dynamic;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using AspNet.Core.ReportForge.Data;

namespace AspNet.Core.ReportForge;

/// <summary>
/// Excel reports from database data: a stored procedure, or a query. Data is read only as far as the report may be
/// rendered (<see cref="IExcelReportEngine.MaxRows"/>): one row more than that proves the limit is exceeded and the report is
/// refused with <see cref="ReportLimitExceededException"/>, instead of loading everything first.
/// </summary>
/// <remarks>
/// Parameters travel only as database parameters and the procedure runs as a stored procedure call, never as built SQL.
/// Global query filters of the context stay in force for queries; nothing here turns them off.
/// </remarks>
public static partial class ExcelReportExtensions
{
    // schema.name or name, letters, digits and underscores; or the same in square brackets.
    [GeneratedRegex(@"^(?:[A-Za-z0-9_]+|\[[A-Za-z0-9_ ]+\])(?:\.(?:[A-Za-z0-9_]+|\[[A-Za-z0-9_ ]+\]))?$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ProcedureName();

    /// <summary>
    /// Runs the procedure named in the report's <c>{name}.sp.json</c> and renders the workbook from its result sets, which the
    /// file names (a list for each, or one row): a template reads them as <c>{{#Lines}}</c>, <c>{{Summary.Total}}</c> and so on.
    /// Only the parameters you pass are sent; the sample values in the sidecar are never used.
    /// </summary>
    /// <exception cref="ReportLimitExceededException">A result set has more rows than the engine renders.</exception>
    public static async Task<byte[]> RenderExcelFromSpAsync(this IExcelReportEngine engine, IStoredProcedureExecutor executor,
        string reportPath, object? parameters = null, ExcelRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(executor);
        var procedure = await executor.FindReportProcedureAsync(reportPath, cancellationToken)
            ?? throw new ReportDataException($"'{reportPath}' has no .sp.json naming its procedure.");
        return await engine.RenderExcelFromProcedureAsync(
            executor, procedure.Name, reportPath, parameters, procedure.ResultSets, options, cancellationToken);
    }

    /// <summary>
    /// Runs a stored procedure and renders the workbook from its result sets, named in <paramref name="resultSets"/> in the order the
    /// procedure returns them (none: one set, read as <c>Rows</c>).
    /// </summary>
    /// <param name="engine">The Excel engine.</param>
    /// <param name="executor">Runs the procedure on the application's context.</param>
    /// <param name="procedure">The procedure, as <c>name</c> or <c>schema.name</c>; letters, digits and underscores only, or in square brackets.</param>
    /// <param name="templatePath">The <c>.xlsx</c> template.</param>
    /// <param name="parameters">See <see cref="IStoredProcedureExecutor.ExecuteAsync"/>.</param>
    /// <param name="resultSets">What the procedure returns.</param>
    /// <param name="options">Tenant, timeout and JSON binding. The timeout also bounds the database call.</param>
    /// <param name="cancellationToken">Cancels the database call and the render.</param>
    /// <exception cref="ArgumentException">The procedure name is not an identifier.</exception>
    /// <exception cref="ReportLimitExceededException">A result set has more rows than the engine renders.</exception>
    public static async Task<byte[]> RenderExcelFromProcedureAsync(this IExcelReportEngine engine, IStoredProcedureExecutor executor,
        string procedure, string templatePath, object? parameters = null, IReadOnlyList<ResultSet>? resultSets = null,
        ExcelRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(executor);
        if (procedure is null || !ProcedureName().IsMatch(procedure))
            throw new ArgumentException("A procedure name is letters, digits and underscores, with an optional schema: dbo.usp_Report.", nameof(procedure));

        using var limit = WithTimeout(options, cancellationToken);
        var model = executor is IRowLimitedProcedureExecutor bounded && engine.MaxRows < int.MaxValue
            ? await bounded.ExecuteAsync(procedure, parameters, resultSets, engine.MaxRows, limit.Token)
            : await executor.ExecuteAsync(procedure, parameters, resultSets, limit.Token);
        return await engine.RenderExcelAsync(templatePath, model, options, cancellationToken);
    }

    /// <summary>
    /// Renders a query to a workbook. The rows are the list <c>Rows</c> in the template (<c>{{#Rows}}</c>, <c>{{Rows.Name}}</c>); the
    /// properties of <paramref name="headerMetadata"/>, if any, are read as <c>{{Title}}</c> and so on. The query is run without
    /// change tracking, for at most <see cref="IExcelReportEngine.MaxRows"/> plus one rows.
    /// </summary>
    /// <typeparam name="T">The row type: a keyless projection is best. An entity is read as its properties.</typeparam>
    /// <param name="query">The query, including any ordering. The context's global filters apply.</param>
    /// <param name="engine">The Excel engine.</param>
    /// <param name="templatePath">The <c>.xlsx</c> template.</param>
    /// <param name="headerMetadata">An object or dictionary whose entries sit beside <c>Rows</c>. <c>Rows</c> itself cannot be one.</param>
    /// <param name="options">Tenant, timeout and JSON binding. The timeout also bounds the database call.</param>
    /// <param name="cancellationToken">Cancels the database call and the render.</param>
    /// <exception cref="ReportLimitExceededException">The query returns more rows than the engine renders.</exception>
    public static async Task<byte[]> ToExcelReportAsync<T>(this IQueryable<T> query, IExcelReportEngine engine, string templatePath,
        object? headerMetadata = null, ExcelRenderOptions? options = null, CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(engine);

        using var limit = WithTimeout(options, cancellationToken);
        var max = engine.MaxRows;
        var source = query.AsNoTracking();
        // One more than allowed: enough to know the limit is exceeded without reading the rest.
        var rows = await (max < int.MaxValue ? source.Take(max + 1) : source).ToListAsync(limit.Token);
        if (rows.Count > max) throw new ReportLimitExceededException("MaxRows", rows.Count, max);

        var model = new ExpandoObject();
        IDictionary<string, object?> properties = model;
        foreach (var (name, value) in Header(headerMetadata))
            if (!properties.TryAdd(name, value)) throw new ArgumentException($"The header has '{name}' twice.", nameof(headerMetadata));
        if (!properties.TryAdd("Rows", rows)) throw new ArgumentException("The header cannot have a member called 'Rows': that is where the rows go.", nameof(headerMetadata));
        return await engine.RenderExcelAsync(templatePath, model, options, cancellationToken);
    }

    internal static IEnumerable<KeyValuePair<string, object?>> Header(object? metadata)
    {
        var pairs = metadata switch
        {
            null => [],
            IEnumerable<KeyValuePair<string, object?>> typed => typed.ToList(),
            System.Collections.IDictionary dictionary => dictionary.Keys.Cast<object?>()
                .Select(k => new KeyValuePair<string, object?>(k?.ToString() ?? "", k is null ? null : dictionary[k])).ToList(),
            _ => ReadProperties(metadata),
        };

        // The model looks names up ignoring case, so two keys that differ only by case would be ambiguous.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, _) in pairs)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("The header has a null or empty name.", nameof(metadata));
            if (!seen.Add(name))
                throw new ArgumentException($"The header has '{name}' twice (names are compared ignoring case).", nameof(metadata));
        }
        return pairs;
    }

    private static List<KeyValuePair<string, object?>> ReadProperties(object metadata)
    {
        var list = new List<KeyValuePair<string, object?>>();
        foreach (var property in metadata.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(p => p.GetIndexParameters().Length == 0 && p.CanRead))
        {
            try
            {
                list.Add(new(property.Name, property.GetValue(metadata)));
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                throw new InvalidOperationException(
                    $"The header property '{property.Name}' threw {ex.InnerException.GetType().Name}: {ex.InnerException.Message}", ex.InnerException);
            }
        }
        return list;
    }

    // The render's own timeout also stops the database, which can cancel what the engine cannot.
    private static CancellationTokenSource WithTimeout(ExcelRenderOptions? options, CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (options?.Timeout is { } timeout && timeout > TimeSpan.Zero) source.CancelAfter(timeout);
        return source;
    }
}

/// <summary>Large Excel exports from queries, written row by row.</summary>
public static class ExcelExportExtensions
{
    /// <summary>
    /// Streams a query into a workbook: rows are read from the database as they are written, without change tracking, so memory does
    /// not grow with their number. The template must be marked as an export; see <see cref="IExcelExportEngine"/>. The context's global
    /// query filters apply. The database call stays open until the export ends, which is limited by the render timeout.
    /// </summary>
    /// <typeparam name="T">The row type: a keyless projection is best.</typeparam>
    /// <param name="query">The query, including its ordering.</param>
    /// <param name="engine">The export engine.</param>
    /// <param name="templatePath">The <c>.xlsx</c> template.</param>
    /// <param name="destination">Where the workbook goes. Nothing is written unless the export succeeded.</param>
    /// <param name="options">Tenant and timeout.</param>
    /// <param name="cancellationToken">Cancels the database call and the export.</param>
    public static Task ExportToExcelAsync<T>(this IQueryable<T> query, IExcelExportEngine engine, string templatePath, Stream destination,
        ExcelRenderOptions? options = null, CancellationToken cancellationToken = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(engine);
        return engine.ExportAsync(templatePath, query.AsNoTracking().AsAsyncEnumerable(), destination, options, cancellationToken);
    }
}
