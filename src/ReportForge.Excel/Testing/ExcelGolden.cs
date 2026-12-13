using ClosedXML.Excel;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>Compares a rendered workbook with one kept as the expected result, ignoring what changes on every run.</summary>
internal static class ExcelGolden
{
    private const int MostDifferences = 10;

    /// <summary>The differences, as short sentences; empty when the workbooks agree on sheets, values, formulas and number formats.</summary>
    public static List<string> Compare(byte[] actual, byte[] expected)
    {
        var differences = new List<string>();
        using var a = new XLWorkbook(new MemoryStream(actual));
        using var e = new XLWorkbook(new MemoryStream(expected));

        var aNames = a.Worksheets.Select(s => s.Name).ToList();
        var eNames = e.Worksheets.Select(s => s.Name).ToList();
        if (!aNames.SequenceEqual(eNames, StringComparer.Ordinal))
            differences.Add($"Sheets are [{string.Join(", ", aNames)}], expected [{string.Join(", ", eNames)}].");

        foreach (var name in aNames.Intersect(eNames, StringComparer.Ordinal))
        {
            var left = a.Worksheet(name);
            var right = e.Worksheet(name);
            if (left.Visibility != right.Visibility) differences.Add($"{name}: visibility differs.");
            var cells = left.CellsUsed(XLCellsUsedOptions.All).Select(c => c.Address.ToStringRelative())
                .Union(right.CellsUsed(XLCellsUsedOptions.All).Select(c => c.Address.ToStringRelative()))
                .OrderBy(x => x, StringComparer.Ordinal);
            foreach (var address in cells)
            {
                if (differences.Count >= MostDifferences) return differences;
                var l = left.Cell(address);
                var r = right.Cell(address);
                if (Show(l) != Show(r))
                    differences.Add($"{name}!{address}: {Show(l)} (expected {Show(r)}).");
                else if (l.Style.NumberFormat.Format != r.Style.NumberFormat.Format)
                    differences.Add($"{name}!{address}: number format '{l.Style.NumberFormat.Format}' (expected '{r.Style.NumberFormat.Format}').");
            }
        }
        return differences;
    }

    // Values are shown, not compared as objects: long text is cut so that a message stays short.
    private static string Show(IXLCell cell)
    {
        var text = cell.HasFormula ? "=" + cell.FormulaA1 : cell.DataType + " " + cell.GetString();
        return text.Length > 60 ? text[..60] + "…" : text;
    }
}
