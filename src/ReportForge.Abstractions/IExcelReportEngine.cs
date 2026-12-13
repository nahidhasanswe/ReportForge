namespace AspNet.Core.ReportForge;

/// <summary>
/// Settings for one Excel render. <see cref="RenderOptions.Tenant"/> and <see cref="RenderOptions.JsonBinding"/> apply;
/// <see cref="RenderOptions.Watermark"/> and <see cref="RenderOptions.InlineLocalAssets"/> concern HTML and PDF and are ignored.
/// </summary>
public record ExcelRenderOptions : RenderOptions
{
    /// <summary>Time allowed for this render: positive, and at most 30 minutes (longer is refused with <see cref="ArgumentOutOfRangeException"/>). Null uses the configured default.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>The workbook's title property. Null leaves it empty. Control characters are removed.</summary>
    public string? DocumentTitle { get; init; }
}

/// <summary>Renders <c>.xlsx</c> templates found in the reports directory into Excel workbooks.</summary>
/// <remarks>
/// The stream overloads do not hold the whole workbook for the caller, and are the ones to prefer for downloads.
/// Rendering is limited: see the Excel options for the largest report, the number of renders at once and the time allowed.
/// </remarks>
public interface IExcelReportEngine
{
    /// <summary>Renders a report to a workbook using a .NET object as its model.</summary>
    /// <param name="reportPath">Path relative to the reports directory, for example <c>Sales/MonthlySummary.xlsx</c>.</param>
    /// <param name="model">The data the template's placeholders read from.</param>
    /// <param name="options">Tenant, JSON binding and time limit, or null for the defaults.</param>
    /// <param name="cancellationToken">Cancels the render between its steps.</param>
    /// <exception cref="ReportPathException">The path is not a template inside the reports directory.</exception>
    /// <exception cref="ReportNotFoundException">The template does not exist.</exception>
    /// <exception cref="ReportTemplateException">The template is not valid or is not allowed (macros, external links).</exception>
    /// <exception cref="ReportModelException">The model does not fit the template.</exception>
    /// <exception cref="ReportLimitExceededException">The report is larger than a configured limit.</exception>
    /// <exception cref="ReportBusyException">No render slot became free in time.</exception>
    /// <exception cref="ReportExcelException">The workbook could not be produced.</exception>
    Task<byte[]> RenderExcelAsync(string reportPath, object? model = null, ExcelRenderOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The most rows the engine will render (<c>MaxRows</c>). Code that loads data for a report can stop there instead of
    /// reading more than could be used. Engines that do not say report no limit.
    /// </summary>
    int MaxRows => int.MaxValue;

    /// <summary>Renders a report to a workbook using a JSON document as its model.</summary>
    /// <inheritdoc cref="RenderExcelAsync" path="/exception"/>
    Task<byte[]> RenderExcelFromJsonAsync(string reportPath, string json, ExcelRenderOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Renders a report and writes the workbook to <paramref name="destination"/>. Nothing is written unless rendering
    /// succeeds. The stream is left open.
    /// </summary>
    /// <inheritdoc cref="RenderExcelAsync" path="/exception"/>
    Task RenderExcelToStreamAsync(string reportPath, Stream destination, object? model = null,
        ExcelRenderOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Like <see cref="RenderExcelToStreamAsync"/>, with a JSON document as the model.</summary>
    /// <inheritdoc cref="RenderExcelAsync" path="/exception"/>
    Task RenderExcelFromJsonToStreamAsync(string reportPath, string json, Stream destination,
        ExcelRenderOptions? options = null, CancellationToken cancellationToken = default);
}
