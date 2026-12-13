namespace AspNet.Core.ReportForge.Excel;

/// <summary>
/// A model matched to a template and checked against the limits, before any workbook is built: the lists the repeating
/// regions will use, and how large the result will be.
/// </summary>
internal sealed class ResolvedModel
{
    private readonly IReadOnlyList<object?>[] _items;

    public ResolvedModel(object? root, IReadOnlyList<object?>[] items, long rows, long cells, bool lenient = false)
    {
        Root = root;
        _items = items;
        LargestSheetRows = rows;
        Cells = cells;
        Lenient = lenient;
    }

    /// <summary>Names the model does not have give empty cells instead of errors.</summary>
    public bool Lenient { get; }

    public object? Root { get; }

    /// <summary>The most rows any one sheet of the result will have.</summary>
    public long LargestSheetRows { get; }

    /// <summary>An upper estimate of the cells of the whole workbook.</summary>
    public long Cells { get; }

    public IReadOnlyList<object?> ItemsOf(RegionPlan region) => _items[region.Id];

    /// <summary>The same model with each list cut to at most <paramref name="most"/> items, for previews. Counts and limits stay those of the whole.</summary>
    public ResolvedModel Truncated(int most) => new(
        Root, _items.Select(list => list.Count <= most ? list : list.Take(most).ToList()).ToArray(), LargestSheetRows, Cells, Lenient);
}

/// <summary>Matches a model to a template's plan and enforces the size limits.</summary>
internal sealed class ModelResolver(ExcelLimits limits)
{
    /// <exception cref="ReportModelException">A list a region repeats over is missing or is not a list.</exception>
    /// <exception cref="ReportLimitExceededException">The result would be larger than a limit.</exception>
    public ResolvedModel Resolve(TemplatePlan plan, object? root, bool lenient = false)
    {
        var items = new IReadOnlyList<object?>[plan.RegionCount];
        long largestRows = 0, cells = 0;

        foreach (var sheet in plan.Sheets)
        {
            long rows = sheet.LastRow;
            foreach (var region in sheet.Regions)
            {
                var description = $"'{region.Name}' (the repeating region at {region.Sheet}!A{region.StartRow})";
                object? value = null;
                if (!ModelAccessor.TryGet(root, region.Path, out value, out var missing))
                {
                    if (!lenient) throw new ReportModelException($"The model has no list named '{missing}', which {description} needs.");
                    value = null;
                }

                var list = ModelAccessor.Items(value, limits.MaxRows, $"The value of {description}");
                items[region.Id] = list;
                rows += (long)list.Count * region.ItemRows - (region.ItemRows + 2);
            }

            ExcelLimits.Enforce("MaxRows", rows, limits.MaxRows);
            largestRows = Math.Max(largestRows, rows);
            cells += rows * sheet.Columns;
            ExcelLimits.Enforce("MaxCells", cells, limits.MaxCells);
        }
        return new ResolvedModel(root, items, largestRows, cells, lenient);
    }
}
