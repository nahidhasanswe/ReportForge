namespace AspNet.Core.ReportForge;

/// <summary>
/// Renders a report with data from the stored procedure named in its <c>{name}.sp.json</c>.
/// </summary>
/// <remarks>
/// Except in <see cref="PreviewFromSpAsync"/>, only the parameters you pass are sent: the sample values in the
/// sidecar are never used, so a missing argument cannot print somebody else's data. The procedure is not told the
/// tenant; pass it as a parameter where it matters.
/// </remarks>
public static class ReportEngineSpExtensions
{
    /// <summary>Runs the report's procedure and returns the PDF.</summary>
    public static async Task<byte[]> RenderPdfFromSpAsync(this IReportEngine engine, IStoredProcedureExecutor executor,
        string reportPath, object? parameters = null, PdfRenderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var model = await ModelAsync(engine, executor, reportPath, parameters, cancellationToken);
        return await engine.RenderPdfAsync(reportPath, model, options, cancellationToken);
    }

    /// <summary>Runs the report's procedure and writes the PDF to <paramref name="destination"/>.</summary>
    public static async Task RenderPdfFromSpToStreamAsync(this IReportEngine engine, IStoredProcedureExecutor executor,
        string reportPath, Stream destination, object? parameters = null, PdfRenderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var model = await ModelAsync(engine, executor, reportPath, parameters, cancellationToken);
        await engine.RenderPdfToStreamAsync(reportPath, destination, model, options, cancellationToken);
    }

    /// <summary>
    /// HTML for trying a report during development. Without <paramref name="parameters"/> it uses the sample
    /// values from the sidecar, so do not call it on behalf of end users.
    /// </summary>
    public static async Task<string> PreviewFromSpAsync(this IReportEngine engine, IStoredProcedureExecutor executor,
        string reportPath, object? parameters = null, CancellationToken cancellationToken = default)
    {
        var procedure = await ProcedureAsync(engine, executor, reportPath, cancellationToken);
        var model = await executor.ExecuteAsync(procedure.Name, parameters ?? (object?)procedure.SampleParameters,
            procedure.ResultSets, cancellationToken);
        return await engine.RenderHtmlAsync(reportPath, model, cancellationToken);
    }

    private static async Task<object> ModelAsync(IReportEngine engine, IStoredProcedureExecutor executor,
        string reportPath, object? parameters, CancellationToken cancellationToken)
    {
        var procedure = await ProcedureAsync(engine, executor, reportPath, cancellationToken);
        return await executor.ExecuteAsync(procedure.Name, parameters, procedure.ResultSets, cancellationToken);
    }

    private static async Task<ReportProcedure> ProcedureAsync(IReportEngine engine, IStoredProcedureExecutor executor,
        string reportPath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(executor);
        return await executor.FindReportProcedureAsync(reportPath, cancellationToken)
            ?? throw new ReportDataException($"'{reportPath}' has no .sp.json naming its procedure.");
    }
}
