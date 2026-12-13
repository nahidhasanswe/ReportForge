using ClosedXML.Excel;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>Settings of one render that concern the workbook itself.</summary>
/// <param name="EvaluateFormulas">Calculate formulas when the workbook is made, not when it is opened.</param>
/// <param name="DocumentTitle">The workbook's title property.</param>
internal sealed record RenderSettings(bool EvaluateFormulas, string? DocumentTitle);

/// <summary>
/// Turns a template and a model into a workbook. The engine behind it can change without the rest of the library
/// noticing; today it is ClosedXML.
/// </summary>
internal interface IExcelTemplateEngine
{
    /// <summary>Reads a template that has passed the package checks and records where its placeholders and regions are.</summary>
    /// <exception cref="ReportTemplateException">The template's placeholders or regions are not valid. Every problem is listed.</exception>
    TemplatePlan Analyse(byte[] template);

    /// <summary>Builds the workbook. The stream must be seekable and readable as well as writable.</summary>
    /// <exception cref="ReportModelException">The model has no value for a placeholder, or a value cannot be written to a cell.</exception>
    /// <exception cref="OperationCanceledException">Cancelled, checked between steps and every few hundred rows.</exception>
    void Render(byte[] template, TemplatePlan plan, ResolvedModel model, RenderSettings settings, Stream output, CancellationToken cancellationToken);

    /// <summary>
    /// Builds the workbook and hands it over without saving it, for tools that read it (the studio preview). The caller
    /// disposes it.
    /// </summary>
    XLWorkbook Build(byte[] template, TemplatePlan plan, ResolvedModel model, RenderSettings settings, CancellationToken cancellationToken);
}
