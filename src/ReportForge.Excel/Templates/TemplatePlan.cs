namespace AspNet.Core.ReportForge.Excel;

/// <summary>A piece of a cell that is filled in.</summary>
internal abstract record Part;

/// <summary>Text that stays.</summary>
internal sealed record LiteralPart(string Text) : Part;

/// <summary>
/// A value looked up in the model. When <see cref="FromItem"/> is set the path starts at the current item of the
/// repeating region the cell is in (an empty path is the item itself), otherwise at the model.
/// </summary>
internal sealed record HolePart(string[] Path, bool FromItem, string Source) : Part;

/// <summary>A cell with placeholders, with its place in the template as written.</summary>
/// <param name="Row">Row in the template.</param>
/// <param name="Column">Column in the template.</param>
/// <param name="Address">For messages, for example <c>Summary!C7</c>.</param>
/// <param name="Hint">What the cell's number format suggests the value is, for sample data.</param>
/// <param name="Parts">The cell's text, cut into pieces.</param>
/// <param name="Format">A number or date format for the cell, from <c>{{Name:format}}</c>.</param>
/// <param name="WholeCell">The cell holds nothing but one placeholder, so the value keeps its type.</param>
internal sealed record CellPlan(
    int Row, int Column, string Address, IReadOnlyList<Part> Parts, string? Format, bool WholeCell, SampleHint Hint = SampleHint.Text);

/// <summary>What kind of value a cell's number format suggests, for sample data.</summary>
internal enum SampleHint { Text, Number, Date }

/// <summary>
/// Rows that repeat for every item of a list. <see cref="StartRow"/> and <see cref="EndRow"/> are the marker rows; the
/// rows between them are the template of one item.
/// </summary>
internal sealed record RegionPlan(
    int Id, string Sheet, string[] Path, int StartRow, int EndRow, int Columns, IReadOnlyList<CellPlan> Cells)
{
    public string Name => string.Join('.', Path);

    /// <summary>Rows in the template of one item.</summary>
    public int ItemRows => EndRow - StartRow - 1;
}

/// <summary>Everything the engine needs to know about one sheet, found once when the template is loaded.</summary>
internal sealed record SheetPlan(
    string Name, int LastRow, int Columns, IReadOnlyList<CellPlan> Scalars, IReadOnlyList<RegionPlan> Regions);

/// <summary>What a placeholder reads.</summary>
internal enum PlaceholderKind { Value, ItemField, Item }

/// <summary>One placeholder in the template, for tools that list or check them.</summary>
internal sealed record PlaceholderInfo(string Sheet, string Address, string Path, PlaceholderKind Kind, string? Region);

/// <summary>The result of reading a template: where every placeholder and repeating region is.</summary>
internal sealed record TemplatePlan(IReadOnlyList<SheetPlan> Sheets, IReadOnlyList<PlaceholderInfo> Placeholders)
{
    public int RegionCount => Sheets.Sum(s => s.Regions.Count);
}
