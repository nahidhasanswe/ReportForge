namespace AspNet.Core.ReportForge.Testing;

/// <summary>One change to a cell of a template. Exactly one of <see cref="Value"/>, <see cref="Formula"/> or <see cref="Clear"/> is given.</summary>
internal sealed class CellEdit
{
    /// <summary>The worksheet's name.</summary>
    public string Sheet { get; init; } = "";

    /// <summary>The cell's address, for example <c>B2</c>.</summary>
    public string Cell { get; init; } = "";

    /// <summary>Text for the cell. It stays text, even if it starts with <c>=</c>.</summary>
    public string? Value { get; init; }

    /// <summary>A formula for the cell, with or without the leading <c>=</c>.</summary>
    public string? Formula { get; init; }

    /// <summary>Empties the cell.</summary>
    public bool Clear { get; init; }
}

/// <summary>Reads and changes the templates of one non-HTML format, for assistants that cannot edit them as text. The Excel package adds one.</summary>
internal interface IReportFormatEditor
{
    ReportFormat Format { get; }

    /// <summary>The most bytes a template may have, so a caller can refuse a larger one before decoding it.</summary>
    long MaxTemplateBytes { get; }

    /// <summary>The template's cells and placeholders, and the version to give back when changing it.</summary>
    Task<object> ReadAsync(ReportDescriptor report, CancellationToken cancellationToken);

    /// <summary>Applies the edits, checks the result like any template, and saves it only if it passes.</summary>
    Task<object> EditAsync(ReportDescriptor report, string version, IReadOnlyList<CellEdit> edits, CancellationToken cancellationToken);

    /// <summary>Saves a workbook as a new template (no version) or over an existing one (the version the caller last read).</summary>
    Task<object> UploadAsync(string path, byte[] content, string? version, CancellationToken cancellationToken);
}
