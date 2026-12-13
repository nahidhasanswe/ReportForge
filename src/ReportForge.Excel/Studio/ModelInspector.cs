using System.Text.Json;

namespace AspNet.Core.ReportForge.Excel;

/// <param name="Path">The name as the template writes it.</param>
/// <param name="Cell">Where the placeholder is in the template.</param>
/// <param name="Target">Where its first value lands in the built workbook, since lists move the rows below them. Null when nothing is written.</param>
/// <param name="Kind">scalar, field or item.</param>
/// <param name="Region">The list it is in, if any.</param>
/// <param name="Resolved">Whether the model has a value for it.</param>
internal sealed record PlaceholderStatus(string Path, string Cell, string? Target, string Kind, string? Region, bool Resolved);
internal sealed record RegionStatus(string Name, string Sheet, string Rows, int Items);
internal sealed record Finding(string Severity, string Code, string? Cell, string Message);

/// <summary>What a model gives a template: which placeholders have a value, which members nothing reads, which lists are empty.</summary>
internal sealed record ModelReport(
    List<PlaceholderStatus> Placeholders, List<RegionStatus> Regions, List<string> UnusedMembers, List<Finding> Findings);

/// <summary>Checks a model against a template without building anything. Messages name cells, placeholders and members, never values.</summary>
internal static class ModelInspector
{
    private const int ItemsChecked = 200;
    private const int MostFindings = 100;

    public static ModelReport Inspect(PreparedTemplate template, ResolvedModel model, bool findUnused)
    {
        var report = new ModelReport([], [], [], []);

        foreach (var sheet in template.Plan.Sheets)
        {
            // Each list adds its items' rows and takes away its marker rows and template rows.
            var added = sheet.Regions.Select(r => model.ItemsOf(r).Count * r.ItemRows - (r.ItemRows + 2)).ToArray();
            int Shifted(int row) => row + Enumerable.Range(0, added.Length).Where(j => sheet.Regions[j].EndRow < row).Sum(j => added[j]);

            foreach (var cell in sheet.Scalars) Check(report, cell, model.Root, null, null, Shifted(cell.Row));

            for (var j = 0; j < sheet.Regions.Count; j++)
            {
                var region = sheet.Regions[j];
                var items = model.ItemsOf(region);
                var first = region.StartRow + Enumerable.Range(0, j).Sum(i => added[i]);
                report.Regions.Add(new RegionStatus(region.Name, region.Sheet, $"{region.StartRow + 1}:{region.EndRow - 1}", items.Count));
                if (items.Count == 0)
                    Add(report, new Finding("warning", "empty-region", $"{region.Sheet}!A{region.StartRow}", $"The list '{region.Name}' has no items."));

                foreach (var cell in region.Cells)
                    Check(report, cell, model.Root, items, region, items.Count == 0 ? null : first + (cell.Row - region.StartRow - 1));
            }
        }

        if (findUnused && model.Root is JsonElement { ValueKind: JsonValueKind.Object } root)
        {
            JsonModelBinder.FindUnused(root, template.Contract.Root, "", report.UnusedMembers, MostFindings);
        }
        return report;
    }

    private static void Check(ModelReport report, CellPlan cell, object? root, IReadOnlyList<object?>? items, RegionPlan? region, int? renderedRow)
    {
        foreach (var hole in cell.Parts.OfType<HolePart>())
        {
            var path = hole.FromItem ? (hole.Path.Length == 0 ? region!.Name + " (item)" : region!.Name + "." + string.Join('.', hole.Path)) : string.Join('.', hole.Path);
            var kind = !hole.FromItem ? "scalar" : hole.Path.Length == 0 ? "item" : "field";

            var resolved = true;
            if (hole.FromItem)
            {
                for (var i = 0; i < Math.Min(items!.Count, ItemsChecked) && resolved; i++)
                    resolved = ModelAccessor.TryGet(items[i], hole.Path, out var value, out _) && value is not null;
            }
            else
            {
                resolved = ModelAccessor.TryGet(root, hole.Path, out var value, out _) && value is not null;
            }

            report.Placeholders.Add(new PlaceholderStatus(path, cell.Address, renderedRow is { } row ? Target(cell, row) : null, kind, region?.Name, resolved));
            if (!resolved)
                Add(report, new Finding("error", "unresolved-placeholder", cell.Address, $"No value for '{path}'."));
        }
    }

    // "Sheet!B4" with the row it has in the built workbook.
    private static string Target(CellPlan cell, int row)
    {
        var bang = cell.Address.LastIndexOf('!');
        var column = new string(cell.Address[(bang + 1)..].TakeWhile(char.IsLetter).ToArray());
        return cell.Address[..(bang + 1)] + column + row;
    }

    private static void Add(ModelReport report, Finding finding)
    {
        if (report.Findings.Count < MostFindings && !report.Findings.Contains(finding)) report.Findings.Add(finding);
    }
}
