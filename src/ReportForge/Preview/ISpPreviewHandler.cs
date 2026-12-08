namespace AspNet.Core.ReportForge;

/// <summary>The procedure that feeds a report, as the studio shows it.</summary>
/// <param name="Procedure">Its name.</param>
/// <param name="ParametersJson">Example parameter values.</param>
public sealed record SpPreview(string Procedure, string ParametersJson);

/// <summary>
/// Lets the preview studio fill the sample data from a database. Implemented by
/// AspNet.Core.ReportForge.EntityFrameworkCore. The studio calls it only in Development and when <see cref="Enabled"/>.
/// </summary>
public interface ISpPreviewHandler
{
    /// <summary>Whether the application has allowed running procedures from the studio.</summary>
    bool Enabled { get; }

    /// <summary>The report's procedure, or null if it has none.</summary>
    Task<SpPreview?> DescribeAsync(string reportPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs the report's own procedure and returns the model as JSON. Implementations must not let the caller
    /// choose the procedure.
    /// </summary>
    Task<string> RunAsync(string reportPath, string? parametersJson, CancellationToken cancellationToken = default);
}
