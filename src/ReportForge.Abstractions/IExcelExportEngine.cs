using System.Data.Common;
using System.Runtime.CompilerServices;

namespace AspNet.Core.ReportForge;

/// <summary>
/// Large exports: a header and then as many rows as a database or another source can give, written one at a time so that memory
/// does not grow with the number of rows. The template is an ordinary <c>.xlsx</c> file, marked as an export by a file beside it named
/// <c>{name}.xlsx.meta.json</c> containing <c>{ "mode": "stream" }</c>.
/// </summary>
/// <remarks>
/// <para>
/// The template has one sheet. Rows above the first row that contains placeholders are the header, copied with their styles
/// (text, formatting, column widths, frozen panes, merged cells). That first row is the row template: each of its cells is a
/// single placeholder (<c>{{Name}}</c>, <c>{{Customer.City}}</c>, <c>{{Price:#,##0.00}}</c>) and gives the column its member, its
/// style and, optionally, its number format. Nothing may follow it. Conditional formats, data validation, images, charts and tables
/// are not carried into the export.
/// </para>
/// <para>
/// Values are written by the same rules as in other reports: text is text (a value starting with <c>=</c> is not a formula),
/// numbers and dates are typed, and values Excel cannot hold exactly follow the decimal and date policies.
/// </para>
/// </remarks>
public interface IExcelExportEngine
{
    /// <summary>
    /// Writes the template's header and one row for each element of <paramref name="rows"/> to <paramref name="destination"/>.
    /// Nothing is written unless the whole workbook was made. The stream is left open.
    /// </summary>
    /// <typeparam name="TRow">A type with properties, a dictionary with text keys, or a JSON object.</typeparam>
    /// <param name="reportPath">The <c>.xlsx</c> template, whose <c>.meta.json</c> says <c>"mode": "stream"</c>.</param>
    /// <param name="rows">The rows, read once, in order.</param>
    /// <param name="destination">Where the workbook goes.</param>
    /// <param name="options">Tenant and timeout.</param>
    /// <param name="cancellationToken">Cancels the export, including the reading of <paramref name="rows"/>.</param>
    /// <exception cref="ReportLimitExceededException">More rows than the streaming limit, or a workbook larger than the output limit.</exception>
    /// <exception cref="ReportTemplateException">The template is not a valid export template.</exception>
    /// <exception cref="ReportModelException">A row lacks a member the template reads, or has a value that cannot be written.</exception>
    Task ExportAsync<TRow>(string reportPath, IAsyncEnumerable<TRow> rows, Stream destination,
        ExcelRenderOptions? options = null, CancellationToken cancellationToken = default);
}

/// <summary>Turns data sources into the rows <see cref="IExcelExportEngine.ExportAsync{TRow}"/> takes.</summary>
public static class ExcelRows
{
    /// <summary>
    /// The rows of a data reader's current result set, each as a dictionary of its columns (names are matched without regard to
    /// letter case; a database null is null). The reader is read forward once and left open.
    /// </summary>
    public static async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> FromReader(
        DbDataReader reader, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var names = new string[reader.FieldCount];
        for (var i = 0; i < names.Length; i++) names[i] = reader.GetName(i);

        while (await reader.ReadAsync(cancellationToken))
        {
            var row = new Dictionary<string, object?>(names.Length, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < names.Length; i++)
                row[names[i]] = await reader.IsDBNullAsync(i, cancellationToken) ? null : reader.GetValue(i);
            yield return row;
        }
    }
}
