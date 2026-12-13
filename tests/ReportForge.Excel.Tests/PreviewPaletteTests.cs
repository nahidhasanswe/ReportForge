using ClosedXML.Excel;
using static AspNet.Core.ReportForge.Excel.Tests.Xlsx;

namespace AspNet.Core.ReportForge.Excel.Tests;

/// <summary>A workbook's own list of indexed colours (written by Apple Numbers) is used by the preview.</summary>
public sealed class PreviewPaletteTests
{
    private static byte[] Indexed()
    {
        using var wb = new XLWorkbook();
        var cell = wb.AddWorksheet("S").Cell("A1");
        cell.Value = "x";
        cell.Style.Fill.PatternType = XLFillPatternValues.Solid;
        cell.Style.Fill.BackgroundColor = XLColor.Red;
        return Edit(Save(wb), zip =>
        {
            var styles = Read(zip, "xl/styles.xml");
            Put(zip, "xl/styles.xml", styles.Replace("<x:fgColor rgb=\"FFFF0000\" />", "<x:fgColor indexed=\"10\" />"));
        });
    }

    private static string Html(byte[] bytes, bool pass)
    {
        using var wb = new XLWorkbook(new MemoryStream(bytes));
        var preview = WorkbookHtmlPreview.Build(wb, 100, 1_000_000, pass ? bytes : null);
        return preview.Css + string.Concat(preview.Sheets.Select(s => s.Html));
    }

    [Fact]
    public void Without_a_custom_list_the_built_in_colour_is_used()
        => Assert.Contains("#ff0000", Html(Indexed(), pass: true));

    [Fact]
    public void A_custom_list_replaces_the_built_in_colour()
    {
        var bytes = Edit(Indexed(), zip =>
        {
            var styles = Read(zip, "xl/styles.xml");
            var list = string.Concat(Enumerable.Range(0, 11).Select(i => i == 10 ? "<x:rgbColor rgb=\"ffeef3f4\"/>" : "<x:rgbColor rgb=\"ff000000\"/>"));
            Put(zip, "xl/styles.xml", styles.Replace("</x:styleSheet>", $"<x:colors><x:indexedColors>{list}</x:indexedColors></x:colors></x:styleSheet>"));
        });
        var html = Html(bytes, pass: true);
        Assert.Contains("#eef3f4", html);
        Assert.DoesNotContain("#ff0000", html);
    }
}
