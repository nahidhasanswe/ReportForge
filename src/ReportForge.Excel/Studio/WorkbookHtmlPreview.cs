using System.Globalization;
using System.Net;
using System.Text;
using ClosedXML.Excel;

namespace AspNet.Core.ReportForge.Excel;

internal sealed record SheetPreview(
    string Name, bool Hidden, int Rows, int ShownRows, int Columns, bool Truncated, string Html, IReadOnlyList<string> Notes);

internal sealed record WorkbookPreview(IReadOnlyList<SheetPreview> Sheets, string Css);

/// <summary>
/// An approximate picture of a workbook as HTML. Everything that comes from the workbook is encoded text; the styling is
/// a fixed set of CSS properties written here from the cell's style, never a string taken from the workbook. Cells that
/// look like links are text. Shared styles become classes, so a large sheet stays small.
/// </summary>
internal static class WorkbookHtmlPreview
{
    private const int MaxColumns = 100;
    private const int MaxCellText = 200;

    private const string BaseCss =
        "table{border-collapse:collapse;table-layout:fixed;font:13px/1.3 sans-serif;color:#000;background:#fff}" +
        "td{padding:1px 3px;overflow:hidden;white-space:nowrap;text-overflow:clip;border:1px solid #e3e3e3;vertical-align:bottom}" +
        ".f{color:#888;font-style:italic}.n{font:12px sans-serif;color:#666;margin:6px 0}";

    /// <exception cref="ReportLimitExceededException">The preview would be larger than <paramref name="maxBytes"/>.</exception>
    public static WorkbookPreview Build(XLWorkbook workbook, int maxRows, int maxBytes, byte[]? template = null)
    {
        var palette = CustomPalette(template);
        var classes = new Dictionary<string, string>(StringComparer.Ordinal);
        long size = 0;
        var sheets = new List<SheetPreview>();

        foreach (var sheet in workbook.Worksheets)
        {
            var hidden = sheet.Visibility != XLWorksheetVisibility.Visible;
            var used = sheet.RangeUsed();
            var rows = used?.LastRow().RowNumber() ?? 0;
            var columns = used?.LastColumn().ColumnNumber() ?? 0;
            var notes = new List<string>();

            if (hidden || used is null)
            {
                sheets.Add(new SheetPreview(sheet.Name, hidden, rows, 0, columns, false, "", notes));
                continue;
            }

            var shownRows = Math.Min(rows, maxRows);
            var shownColumns = Math.Min(columns, MaxColumns);
            if (shownColumns < columns) notes.Add($"Showing {shownColumns} of {columns} columns.");
            if (sheet.Pictures.Count > 0) notes.Add($"{sheet.Pictures.Count} image(s) are not shown.");

            var html = new StringBuilder();
            AppendSheet(html, sheet, shownRows, shownColumns, classes, palette);
            size += html.Length;
            if (size > maxBytes) throw new ReportLimitExceededException("StudioPreviewMaxBytes", size, maxBytes);

            sheets.Add(new SheetPreview(sheet.Name, false, rows, shownRows, columns, shownRows < rows, html.ToString(), notes));
        }

        var css = new StringBuilder(BaseCss);
        foreach (var (rule, name) in classes) css.Append('.').Append(name).Append('{').Append(rule).Append('}');
        return new WorkbookPreview(sheets, css.ToString());
    }

    private static void AppendSheet(StringBuilder html, IXLWorksheet sheet, int rows, int columns, Dictionary<string, string> classes, string?[]? palette)
    {
        // A merged range is written once, in its first cell; the cells it covers are left out.
        var spans = new Dictionary<(int, int), (int Rows, int Columns)>();
        var covered = new HashSet<(int, int)>();
        foreach (var merged in sheet.MergedRanges)
        {
            int r1 = merged.RangeAddress.FirstAddress.RowNumber, c1 = merged.RangeAddress.FirstAddress.ColumnNumber;
            if (r1 > rows || c1 > columns) continue;
            int r2 = Math.Min(merged.RangeAddress.LastAddress.RowNumber, rows), c2 = Math.Min(merged.RangeAddress.LastAddress.ColumnNumber, columns);
            spans[(r1, c1)] = (r2 - r1 + 1, c2 - c1 + 1);
            for (var r = r1; r <= r2; r++)
                for (var c = c1; c <= c2; c++)
                    if (r != r1 || c != c1) covered.Add((r, c));
        }

        var frozen = Math.Min(sheet.SheetView.SplitRow, rows);
        var stickyTop = 0;

        html.Append("<table><colgroup>");
        for (var c = 1; c <= columns; c++)
            html.Append("<col style=\"width:").Append(Px(sheet.Column(c).Width * 7 + 5)).Append("px\">");
        html.Append("</colgroup><tbody>");

        for (var r = 1; r <= rows; r++)
        {
            var height = Px(sheet.Row(r).Height * 4.0 / 3.0);
            html.Append("<tr data-r=\"").Append(r).Append("\" style=\"height:").Append(height).Append("px\">");
            for (var c = 1; c <= columns; c++)
            {
                if (covered.Contains((r, c))) continue;
                var cell = sheet.Cell(r, c);
                html.Append("<td data-c=\"").Append(c).Append('"');
                if (spans.TryGetValue((r, c), out var span))
                {
                    if (span.Rows > 1) html.Append(" rowspan=\"").Append(span.Rows).Append('"');
                    if (span.Columns > 1) html.Append(" colspan=\"").Append(span.Columns).Append('"');
                }

                var rule = StyleOf(cell, r <= frozen ? stickyTop : null, palette);
                var isFormula = cell.HasFormula;
                var name = rule.Length == 0 ? null : Class(classes, rule);
                if (isFormula) name = name is null ? "f" : name + " f";
                if (name is not null) html.Append(" class=\"").Append(name).Append('"');
                if (isFormula) html.Append(" title=\"").Append(WebUtility.HtmlEncode("=" + Clip(cell.FormulaA1))).Append('"');
                html.Append('>').Append(WebUtility.HtmlEncode(TextOf(cell))).Append("</td>");
            }
            html.Append("</tr>");
            if (r <= frozen) stickyTop += height;
        }
        html.Append("</tbody></table>");
    }

    private static string TextOf(IXLCell cell)
    {
        if (cell.HasFormula) return "(formula)";
        if (cell.IsEmpty(XLCellsUsedOptions.Contents)) return "";
        string text;
        try { text = cell.GetFormattedString(); }
        catch (Exception e) when (e is FormatException or InvalidCastException or ArgumentException) { text = cell.GetString(); }
        return Clip(text);
    }

    private static string Clip(string text) => text.Length <= MaxCellText ? text : text[..MaxCellText] + "…";

    private static string Class(Dictionary<string, string> classes, string rule)
    {
        if (!classes.TryGetValue(rule, out var name)) classes[rule] = name = "s" + classes.Count.ToString(CultureInfo.InvariantCulture);
        return name;
    }

    // Only fixed words and numbers go into a rule, and colours are formatted here from their parts.
    private static string StyleOf(IXLCell cell, int? stickyTop, string?[]? palette)
    {
        var style = cell.Style;
        var css = new StringBuilder();

        if (style.Font.Bold) css.Append("font-weight:700;");
        if (style.Font.Italic) css.Append("font-style:italic;");
        if (style.Font.Underline != XLFontUnderlineValues.None) css.Append("text-decoration:underline;");
        if (Hex(style.Font.FontColor, palette) is { } font && font != "#000000") css.Append("color:").Append(font).Append(';');

        var filled = style.Fill.PatternType == XLFillPatternValues.Solid ? Hex(style.Fill.BackgroundColor, palette) : null;
        if (filled is not null) css.Append("background:").Append(filled).Append(';');

        var align = style.Alignment.Horizontal switch
        {
            XLAlignmentHorizontalValues.Center or XLAlignmentHorizontalValues.CenterContinuous => "center",
            XLAlignmentHorizontalValues.Right => "right",
            XLAlignmentHorizontalValues.Left => "left",
            _ => cell.DataType is XLDataType.Number or XLDataType.DateTime or XLDataType.TimeSpan ? "right" : null,
        };
        if (align is not null) css.Append("text-align:").Append(align).Append(';');
        if (style.Alignment.WrapText) css.Append("white-space:pre-wrap;");

        Border(css, "top", style.Border.TopBorder);
        Border(css, "right", style.Border.RightBorder);
        Border(css, "bottom", style.Border.BottomBorder);
        Border(css, "left", style.Border.LeftBorder);

        if (stickyTop is { } top)
            css.Append("position:sticky;top:").Append(top).Append("px;z-index:1;").Append(filled is null ? "background:#fff;" : "");
        return css.ToString();
    }

    private static void Border(StringBuilder css, string side, XLBorderStyleValues style)
    {
        var width = style switch
        {
            XLBorderStyleValues.None => 0,
            XLBorderStyleValues.Medium or XLBorderStyleValues.Thick or XLBorderStyleValues.MediumDashed => 2,
            _ => 1,
        };
        if (width > 0) css.Append("border-").Append(side).Append(':').Append(width).Append("px solid #000;");
    }

    // A workbook may replace Excel's built-in indexed colours with its own list (Apple Numbers does). ClosedXML
    // only knows the built-in one, so read the file's list and use it for indexed colours.
    private static string?[]? CustomPalette(byte[]? template)
    {
        if (template is null) return null;
        try
        {
            using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(template, writable: false), System.IO.Compression.ZipArchiveMode.Read);
            var entry = zip.GetEntry("xl/styles.xml");
            if (entry is null || entry.Length > 4_000_000) return null;
            using var stream = entry.Open();
            var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null };
            var doc = System.Xml.Linq.XDocument.Load(System.Xml.XmlReader.Create(stream, settings));
            var colors = doc.Descendants().Where(e => e.Name.LocalName == "rgbColor" && e.Parent?.Name.LocalName == "indexedColors")
                .Select(e => (string?)e.Attribute("rgb")).Take(256).ToArray();
            return colors.Length == 0 ? null : colors.Select(c => c is { Length: 8 } ? "#" + c[2..].ToLowerInvariant() : null).ToArray();
        }
        catch (Exception e) when (e is InvalidDataException or System.Xml.XmlException or IOException)
        {
            return null;
        }
    }

    private static string? Hex(XLColor color, string?[]? palette)
    {
        try
        {
            if (palette is not null && color.ColorType == XLColorType.Indexed && color.Indexed < palette.Length && palette[color.Indexed] is { } custom)
                return custom;
            if (color.ColorType == XLColorType.Color && color.Color.A == 0) return null;
            var c = color.Color;
            return string.Create(CultureInfo.InvariantCulture, $"#{c.R:x2}{c.G:x2}{c.B:x2}");
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    private static int Px(double value) => (int)Math.Clamp(Math.Round(value), 1, 2_000);
}
