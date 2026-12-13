using System.Text.Json;
using System.Text.Json.Nodes;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>
/// Builds a skeleton for a template's sample data from the placeholders it uses: a value of the kind the cell's number
/// format suggests, nested objects for dotted names, and one item in each list. Existing sample data can be completed
/// with the members it lacks, never changed.
/// </summary>
internal static class SampleBuilder
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <exception cref="ReportModelException">The existing sample is not a JSON object.</exception>
    public static string Build(TemplatePlan plan, string? existing)
    {
        var skeleton = new JsonObject();
        foreach (var sheet in plan.Sheets)
        {
            foreach (var cell in sheet.Scalars) AddHoles(skeleton, cell, null);
            foreach (var region in sheet.Regions)
            {
                var list = Descend(skeleton, region.Path, asList: true) as JsonArray;
                if (list is null) continue;
                if (list.Count == 0) list.Add(null);

                var item = new JsonObject();
                JsonNode? only = null;
                foreach (var cell in region.Cells)
                {
                    foreach (var hole in cell.Parts.OfType<HolePart>())
                    {
                        if (!hole.FromItem) AddHole(skeleton, hole, cell);
                        else if (hole.Path.Length == 0) only = Value(cell);
                        else AddHole(item, hole, cell);
                    }
                }
                list[0] = only is not null && item.Count == 0 ? only : item;
            }
        }

        if (string.IsNullOrWhiteSpace(existing)) return skeleton.ToJsonString(Indented);

        JsonNode? current;
        try
        {
            current = JsonNode.Parse(existing, documentOptions: new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException)
        {
            throw new ReportModelException("The sample is not valid JSON, so it cannot be completed.");
        }
        if (current is not JsonObject target) throw new ReportModelException("The sample must be a JSON object, so that it can be completed.");
        AddMissing(target, skeleton);
        return target.ToJsonString(Indented);
    }

    private static void AddHoles(JsonObject root, CellPlan cell, JsonObject? item)
    {
        foreach (var hole in cell.Parts.OfType<HolePart>()) AddHole(hole.FromItem ? item! : root, hole, cell);
    }

    private static void AddHole(JsonObject owner, HolePart hole, CellPlan cell)
    {
        if (hole.Path.Length == 0) return;
        if (Descend(owner, hole.Path[..^1], asList: false) is not JsonObject parent) return;
        var name = hole.Path[^1];
        if (!parent.Any(m => string.Equals(m.Key, name, StringComparison.OrdinalIgnoreCase))) parent[name] = Value(cell);
    }

    private static JsonNode Value(CellPlan cell) => cell.Hint switch
    {
        SampleHint.Number => JsonValue.Create(0)!,
        SampleHint.Date => JsonValue.Create("2024-01-01")!,
        _ => JsonValue.Create("")!,
    };

    // The object (or, for the last name of a list, the array) at a path, made where it is missing. Null when something else is there.
    private static JsonNode? Descend(JsonObject from, string[] path, bool asList)
    {
        JsonObject current = from;
        for (var i = 0; i < path.Length; i++)
        {
            var name = path[i];
            var key = current.Select(m => m.Key).FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
            var last = i == path.Length - 1;
            if (key is null)
            {
                current[name] = last && asList ? new JsonArray() : new JsonObject();
                key = name;
            }
            var next = current[key];
            if (last) return asList ? next as JsonArray : next as JsonObject;
            if (next is not JsonObject nested) return null;
            current = nested;
        }
        return current;
    }

    // Adds what the skeleton has and the sample lacks, matching names without regard to letter case.
    private static void AddMissing(JsonObject target, JsonObject skeleton)
    {
        foreach (var (name, wanted) in skeleton.ToList())
        {
            var key = target.Select(m => m.Key).FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
            if (key is null) { target[name] = wanted?.DeepClone(); continue; }

            switch (target[key], wanted)
            {
                case (JsonObject have, JsonObject want):
                    AddMissing(have, want);
                    break;
                case (JsonArray haveList, JsonArray wantList) when wantList.Count > 0 && wantList[0] is JsonObject wantItem:
                    foreach (var element in haveList.OfType<JsonObject>()) AddMissing(element, wantItem);
                    break;
            }
        }
    }
}
