using System.Text.Json;

namespace AspNet.Core.ReportForge.Excel;

internal sealed record PlaceholderStatus(string Path, string Cell, string Kind, string? Region, bool Resolved);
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
            foreach (var cell in sheet.Scalars) Check(report, cell, model.Root, null, null);

            foreach (var region in sheet.Regions)
            {
                var items = model.ItemsOf(region);
                report.Regions.Add(new RegionStatus(region.Name, region.Sheet, $"{region.StartRow + 1}:{region.EndRow - 1}", items.Count));
                if (items.Count == 0)
                    Add(report, new Finding("warning", "empty-region", $"{region.Sheet}!A{region.StartRow}", $"The list '{region.Name}' has no items."));

                foreach (var cell in region.Cells) Check(report, cell, model.Root, items, region);
            }
        }

        if (findUnused && model.Root is JsonElement { ValueKind: JsonValueKind.Object } root)
        {
            JsonModelBinder.FindUnused(root, template.Contract.Root, "", report.UnusedMembers, MostFindings);
        }
        return report;
    }

    private static void Check(ModelReport report, CellPlan cell, object? root, IReadOnlyList<object?>? items, RegionPlan? region)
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

            report.Placeholders.Add(new PlaceholderStatus(path, cell.Address, kind, region?.Name, resolved));
            if (!resolved)
                Add(report, new Finding("error", "unresolved-placeholder", cell.Address, $"No value for '{path}'."));
        }
    }

    private static void Add(ModelReport report, Finding finding)
    {
        if (report.Findings.Count < MostFindings && !report.Findings.Contains(finding)) report.Findings.Add(finding);
    }
}
