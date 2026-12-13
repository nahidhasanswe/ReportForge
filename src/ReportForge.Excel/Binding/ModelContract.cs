namespace AspNet.Core.ReportForge.Excel;

/// <summary>
/// What a template expects of its data, as a tree of names: the scalars it reads, and the lists it repeats with the
/// names it reads from each item. Built from the template's plan, which is kept with the template.
/// </summary>
internal sealed class ModelContract
{
    public sealed class Node
    {
        public Dictionary<string, Node> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The whole value is used, whatever it holds.</summary>
        public bool Whole { get; set; }

        /// <summary>The value is a list; this is the shape of one item.</summary>
        public Node? Item { get; set; }

        public Node Child(string name)
        {
            if (!Children.TryGetValue(name, out var node)) Children[name] = node = new Node();
            return node;
        }
    }

    public Node Root { get; } = new();

    public static ModelContract From(TemplatePlan plan)
    {
        var contract = new ModelContract();
        foreach (var sheet in plan.Sheets)
        {
            foreach (var cell in sheet.Scalars) Add(contract.Root, cell, null);
            foreach (var region in sheet.Regions)
            {
                var list = Descend(contract.Root, region.Path);
                var item = list.Item ??= new Node();
                foreach (var cell in region.Cells) Add(contract.Root, cell, item);
            }
        }
        return contract;
    }

    private static void Add(Node root, CellPlan cell, Node? item)
    {
        foreach (var part in cell.Parts.OfType<HolePart>())
            Descend(part.FromItem ? item! : root, part.Path).Whole = true;
    }

    private static Node Descend(Node from, string[] path)
    {
        var node = from;
        foreach (var name in path) node = node.Child(name);
        return node;
    }
}
