using ClosedXML.Excel;

namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed record Line(string Name, int Qty, decimal Price);
public sealed record Order(string Customer, DateTime Date, List<Line> Items, List<Line>? Regions = null);

/// <summary>Templates as a designer would make them in Excel, built in code. The first column holds region markers.</summary>
internal static class Templates
{
    private static void Header(IXLWorksheet ws)
    {
        ws.Range("A1:D1").Merge().Value = "Report for {{Customer}}";
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A1").Style.Fill.BackgroundColor = XLColor.LightBlue;
        ws.Cell("A2").Value = "Generated {{Date}}";
    }

    /// <summary>A table with a styled item row (fill, border, number format, height).</summary>
    public static byte[] Table()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("S");
        Header(ws);
        ws.Cell("A4").Value = "Name"; ws.Cell("B4").Value = "Qty"; ws.Cell("C4").Value = "Price";
        ws.Range("A4:C4").Style.Font.Bold = true;
        ws.Cell("A5").Value = "{{#Items}}";
        ws.Cell("A6").Value = "{{Items.Name}}"; ws.Cell("B6").Value = "{{Items.Qty}}"; ws.Cell("C6").Value = "{{Items.Price}}";
        ws.Cell("C6").Style.NumberFormat.Format = "#,##0.00";
        ws.Range("A6:C6").Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        ws.Range("A6:C6").Style.Fill.BackgroundColor = XLColor.LightYellow;
        ws.Row(6).Height = 22;
        ws.Cell("A7").Value = "{{/Items}}";
        ws.Cell("A9").Value = "End of report";
        return Xlsx.Save(wb);
    }

    /// <summary>Merged cells above and below the region.</summary>
    public static byte[] Merges()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("S");
        Header(ws);
        ws.Cell("A4").Value = "{{#Items}}"; ws.Cell("A5").Value = "{{Items.Name}}"; ws.Cell("B5").Value = "{{Items.Qty}}";
        ws.Cell("A6").Value = "{{/Items}}";
        ws.Range("A8:C8").Merge().Value = "Footer note";
        ws.Range("A9:B10").Merge().Value = "Block";
        return Xlsx.Save(wb);
    }

    /// <summary>Totals under the region, including a formula that points at another sheet's rows.</summary>
    public static byte[] Totals()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("S");
        wb.AddWorksheet("Other").Cell("B5").Value = 7;
        Header(ws);
        ws.Cell("A4").Value = "{{#Items}}"; ws.Cell("A5").Value = "{{Items.Name}}"; ws.Cell("B5").Value = "{{Items.Qty}}"; ws.Cell("C5").Value = "{{Items.Price}}";
        ws.Cell("A6").Value = "{{/Items}}";
        ws.Cell("A7").Value = "Total";
        ws.Cell("B7").FormulaA1 = "SUM(B5:B5)";
        ws.Cell("C7").FormulaA1 = "SUM(C5:C5)";
        ws.Cell("D7").FormulaA1 = "SUM(Other!B5:B5)";     // rows of another sheet: must stay as they are
        return Xlsx.Save(wb);
    }

    /// <summary>A conditional format on the item row.</summary>
    public static byte[] ConditionalFormat()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("S");
        Header(ws);
        ws.Cell("A4").Value = "{{#Items}}"; ws.Cell("A5").Value = "{{Items.Name}}"; ws.Cell("B5").Value = "{{Items.Qty}}";
        ws.Cell("A6").Value = "{{/Items}}";
        ws.Range("B5:B5").AddConditionalFormat().WhenGreaterThan(5).Fill.SetBackgroundColor(XLColor.Red);
        return Xlsx.Save(wb);
    }

    /// <summary>Two sheets, each with its own region over its own list.</summary>
    public static byte[] TwoSheets()
    {
        using var wb = new XLWorkbook();
        var a = wb.AddWorksheet("A");
        var b = wb.AddWorksheet("B");
        Header(a);
        a.Cell("A4").Value = "{{#Items}}"; a.Cell("A5").Value = "{{Items.Name}}"; a.Cell("A6").Value = "{{/Items}}";
        b.Cell("A1").Value = "{{#Regions}}"; b.Cell("A2").Value = "{{Regions.Name}}"; b.Cell("B2").Value = "{{Regions.Qty}}"; b.Cell("A3").Value = "{{/Regions}}";
        return Xlsx.Save(wb);
    }

    /// <summary>An item that takes two rows, with text and a formula that do not come from the model.</summary>
    public static byte[] TwoRowItem()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("S");
        ws.Cell("A1").Value = "{{#Items}}";
        ws.Cell("A2").Value = "{{Items.Name}}"; ws.Cell("B2").Value = "{{Items.Qty}}"; ws.Cell("C2").Value = "{{Items.Price}}";
        ws.Cell("D2").FormulaA1 = "B2*C2";
        ws.Cell("A3").Value = "Note"; ws.Cell("B3").Value = "{{Currency}}";
        ws.Range("A2:D2").Style.Font.Bold = true;
        ws.Cell("A4").Value = "{{/Items}}";
        ws.Cell("A5").Value = "after";
        return Xlsx.Save(wb);
    }

    /// <summary>A list of plain values, read with {{.}}.</summary>
    public static byte[] ListOfValues()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("S");
        ws.Cell("A1").Value = "{{#Names}}"; ws.Cell("A2").Value = "{{.}}"; ws.Cell("B2").Value = "item: {{.}}"; ws.Cell("A3").Value = "{{/Names}}";
        return Xlsx.Save(wb);
    }

    /// <summary>One cell with a format override, one with a date.</summary>
    public static byte[] Formats()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("S");
        ws.Cell("A1").Value = "{{Amount:#,##0.0}}";
        ws.Cell("A2").Value = "{{When}}";
        ws.Cell("A3").Value = "{{Name}}";
        ws.Cell("A4").Value = "Amount {{Amount}} on {{When}} for {{Name}}";
        return Xlsx.Save(wb);
    }

    /// <summary>A sheet with values only, no placeholders, to build errors on.</summary>
    public static byte[] Sheet(Action<IXLWorksheet> build, string name = "S")
    {
        using var wb = new XLWorkbook();
        build(wb.AddWorksheet(name));
        return Xlsx.Save(wb);
    }

    /// <summary>One wide sheet for size tests: <paramref name="columns"/> columns in the item row.</summary>
    public static byte[] Wide(int columns)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("S");
        ws.Cell("A1").Value = "{{#Items}}";
        for (var c = 1; c <= columns; c++)
        {
            ws.Cell(2, c).Value = (c % 3) switch { 0 => "{{Items.Price}}", 1 => "{{Items.Name}}", _ => "{{Items.Qty}}" };
            ws.Cell(2, c).Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        }
        ws.Cell("A3").Value = "{{/Items}}";
        return Xlsx.Save(wb);
    }

    public static Order SampleOrder(int items = 4, string customer = "ACME") => new(
        customer, new DateTime(2026, 12, 13),
        Enumerable.Range(1, items).Select(i => new Line("Item " + i, i % 9, i * 1.25m)).ToList(),
        Enumerable.Range(1, 3).Select(i => new Line("Region " + i, i, i)).ToList());

    /// <summary>The workbook a render produced.</summary>
    public static XLWorkbook Open(byte[] xlsx) => new(new MemoryStream(xlsx));
}
