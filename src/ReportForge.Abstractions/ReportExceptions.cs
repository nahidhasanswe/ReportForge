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
public sealed class ReportQueueFullException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ReportQueueFullException(string message) : base(message) { }
}
