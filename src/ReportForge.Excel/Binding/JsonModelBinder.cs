using System.Text;
using System.Text.Json;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>
/// Turns JSON into a model for a template and checks that it fits. JSON is read as a tree and not as dictionaries, so
/// that a number keeps its digits and text is never taken for a date. Messages name cells and members, never values.
/// </summary>
internal sealed class JsonModelBinder(ExcelLimits limits)
{
    private const int MaxProblems = 20;

    /// <summary>The JSON as bytes, after the size limit.</summary>
    public byte[] ToBytes(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if ((long)json.Length * 3 > limits.MaxJsonBytes)
            ExcelLimits.Enforce("MaxJsonBytes", Encoding.UTF8.GetByteCount(json), limits.MaxJsonBytes);
        return Encoding.UTF8.GetBytes(json);
    }

    /// <exception cref="ReportModelException">Not JSON, or nested deeper than allowed.</exception>
    public JsonDocument Parse(byte[] utf8)
    {
        try
        {
            return JsonDocument.Parse(utf8, new JsonDocumentOptions { MaxDepth = limits.MaxJsonDepth });
        }
        catch (JsonException e)
        {
            throw Invalid(e);
        }
    }

    /// <summary>Reads through the JSON without building anything, to apply the depth limit before another reader sees it.</summary>
    public void CheckShape(byte[] utf8)
    {
        try
        {
            var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = limits.MaxJsonDepth });
            while (reader.Read()) { }
        }
        catch (JsonException e)
        {
            throw Invalid(e);
        }
    }

    private ReportModelException Invalid(JsonException e) => new(
        e.LineNumber is { } line
            ? $"The JSON is not valid at line {line + 1}, position {e.BytePositionInLine + 1}, or is nested deeper than {limits.MaxJsonDepth} levels."
            : "The JSON is not valid.");

    /// <summary>Checks the JSON against what the template reads, by the rules of <paramref name="mode"/>.</summary>
    /// <exception cref="ReportModelException">The JSON does not fit. Every problem found is listed, up to a few.</exception>
    public void Check(TemplatePlan plan, ModelContract contract, JsonElement root, JsonModelBinding mode)
    {
        if (mode == JsonModelBinding.Lenient) return;
        var problems = new List<string>();

        if (root.ValueKind != JsonValueKind.Object)
        {
            if (plan.Placeholders.Count > 0) problems.Add("The JSON must be an object, with a member for each name the template uses.");
        }
        else
        {
            CheckRequired(plan, root, problems);
            if (mode == JsonModelBinding.Exact && problems.Count < MaxProblems)
            {
                var unused = new List<string>();
                FindUnused(root, contract.Root, "", unused, MaxProblems);
                problems.AddRange(unused.Select(name => $"The member '{name}' is not used by the template."));
            }
        }

        if (problems.Count > 0)
            throw new ReportModelException("The JSON does not fit the template. " + string.Join(" ", problems.Take(MaxProblems)) +
                                           (problems.Count > MaxProblems ? " There are more problems." : ""));
    }

    // Every value the template reads must be there and not null; every list must be there.
    private void CheckRequired(TemplatePlan plan, JsonElement root, List<string> problems)
    {
        foreach (var sheet in plan.Sheets)
        {
            foreach (var cell in sheet.Scalars) CheckCell(cell, root, null, null, problems);

            foreach (var region in sheet.Regions)
            {
                if (!ModelAccessor.TryGet(root, region.Path, out var list, out var missing))
                {
                    Add(problems, $"{region.Sheet}!A{region.StartRow}: there is no list '{missing}' for the region '{region.Name}'.");
                    continue;
                }
                if (list is null)
                {
                    Add(problems, $"{region.Sheet}!A{region.StartRow}: the list for the region '{region.Name}' is null.");
                    continue;
                }
                IReadOnlyList<object?> items;
                try { items = ModelAccessor.Items(list, limits.MaxRows, "The value"); }
                catch (ReportModelException) { Add(problems, $"{region.Sheet}!A{region.StartRow}: the value for '{region.Name}' is not a list."); continue; }

                for (var i = 0; i < items.Count && problems.Count < MaxProblems; i++)
                    foreach (var cell in region.Cells) CheckCell(cell, root, items[i], i + 1, problems);
            }
        }
    }

    private static void CheckCell(CellPlan cell, object root, object? item, int? itemNumber, List<string> problems)
    {
        foreach (var hole in cell.Parts.OfType<HolePart>())
        {
            if (problems.Count >= MaxProblems) return;
            var found = ModelAccessor.TryGet(hole.FromItem ? item : root, hole.Path, out var value, out var missing);
            var where = itemNumber is { } n ? $" (item {n})" : "";
            if (!found) Add(problems, $"{cell.Address}{where}: there is no value '{missing}' for {hole.Source}.");
            else if (value is null) Add(problems, $"{cell.Address}{where}: the value for {hole.Source} is null.");
        }
    }

    /// <summary>Members that nothing in the template reads: most often a misspelt column. Lists up to <paramref name="most"/>.</summary>
    internal static void FindUnused(JsonElement element, ModelContract.Node node, string path, List<string> names, int most)
    {
        if (node.Whole || names.Count >= most) return;

        if (node.Item is { } item)
        {
            if (element.ValueKind != JsonValueKind.Array) return;
            foreach (var entry in element.EnumerateArray())
            {
                FindUnused(entry, item, path + "[]", names, most);
                if (names.Count >= most) return;
            }
            return;
        }

        if (element.ValueKind != JsonValueKind.Object) return;
        foreach (var member in element.EnumerateObject())
        {
            var name = path.Length == 0 ? member.Name : path + "." + member.Name;
            if (!node.Children.TryGetValue(member.Name, out var child))
            {
                if (!names.Contains(name)) names.Add(name);
            }
            else FindUnused(member.Value, child, name, names, most);
            if (names.Count >= most) return;
        }
    }

    private static void Add(List<string> problems, string message)
    {
        if (!problems.Contains(message)) problems.Add(message);
    }
}
