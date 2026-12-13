namespace AspNet.Core.ReportForge;

/// <summary>Base class for report errors.</summary>
public abstract class ReportException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The requested path is not allowed.</summary>
public sealed class ReportPathException(string message) : ReportException(message);

/// <summary>The requested template does not exist.</summary>
public sealed class ReportNotFoundException(string reportPath)
    : ReportException($"Report '{reportPath}' was not found.");

/// <summary>The model or JSON payload does not fit the template.</summary>
public sealed class ReportModelException(string message, Exception? inner = null) : ReportException(message, inner);

/// <summary>A PDF could not be produced.</summary>
public sealed class ReportPdfException(string message, Exception? inner = null) : ReportException(message, inner);

/// <summary>One compiler message, with the position in the template when known.</summary>
public sealed record ReportDiagnostic(string? File, int Line, int Column, string Message);

/// <summary>A template failed to compile.</summary>
public sealed class ReportCompilationException(IReadOnlyList<ReportDiagnostic> diagnostics, Exception inner)
    : ReportException(Describe(diagnostics), inner)
{
    /// <summary>Compiler messages.</summary>
    public IReadOnlyList<ReportDiagnostic> Diagnostics { get; } = diagnostics;

    private static string Describe(IReadOnlyList<ReportDiagnostic> diagnostics) =>
        "Report compilation failed." + string.Concat(diagnostics.Select(d =>
            $"{Environment.NewLine}{d.File}({d.Line},{d.Column}): {d.Message}"));
}

/// <summary>The background queue, or the owner's share of it, is full.</summary>
public sealed class ReportQueueFullException(string message) : ReportException(message);

/// <summary>An Excel workbook could not be produced.</summary>
public class ReportExcelException(string message, Exception? inner = null) : ReportException(message, inner);

/// <summary>A report is larger than a configured limit. The message names the limit and the size, never the data.</summary>
public sealed class ReportLimitExceededException(string limit, long observed, long maximum)
    : ReportExcelException($"The report is over the {limit} limit ({observed:N0}, at most {maximum:N0} allowed).")
{
    /// <summary>The name of the limit, for example <c>MaxRows</c>.</summary>
    public string Limit { get; } = limit;

    /// <summary>The size the report reached or was found to have.</summary>
    public long Observed { get; } = observed;

    /// <summary>The configured maximum.</summary>
    public long Maximum { get; } = maximum;
}

/// <summary>One problem found in a template, with its place.</summary>
/// <param name="Location">The sheet and cell, for example <c>Summary!C7</c>, or null for a problem with the file as a whole.</param>
/// <param name="Message">What is wrong.</param>
public sealed record ReportTemplateProblem(string? Location, string Message);

/// <summary>An Excel template is not valid or contains something that is not allowed. All problems found are listed.</summary>
public sealed class ReportTemplateException(IReadOnlyList<ReportTemplateProblem> problems)
    : ReportExcelException(Describe(problems))
{
    /// <summary>Creates the exception for one problem with the file as a whole.</summary>
    public ReportTemplateException(string message) : this([new ReportTemplateProblem(null, message)]) { }

    /// <summary>Everything that was found wrong.</summary>
    public IReadOnlyList<ReportTemplateProblem> Problems { get; } = problems;

    private static string Describe(IReadOnlyList<ReportTemplateProblem> problems) =>
        "The Excel template is not valid." + string.Concat(problems.Select(p =>
            $"{Environment.NewLine}{(p.Location is null ? "" : p.Location + ": ")}{p.Message}"));
}

/// <summary>Every render slot was taken for the whole time allowed to wait. Try again later.</summary>
public sealed class ReportBusyException(string message) : ReportException(message);
