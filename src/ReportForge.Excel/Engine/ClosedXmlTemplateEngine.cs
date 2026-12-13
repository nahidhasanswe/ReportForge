using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>
/// The template engine on ClosedXML. Repeating regions are expanded by the rules the Phase 0 spike found necessary: the
/// marker rows go first, while the sheet is small; rows are inserted once; each generated cell gets the template cell's
/// style assigned (copying ranges was several times slower); then formula ranges that covered the template rows are
/// widened and conditional formats re-pointed at the whole block.
/// </summary>
internal sealed partial class ClosedXmlTemplateEngine : IExcelTemplateEngine
{
    private const int CheckEvery = 512;
    private const string GeneratedBy = "ReportForge";

    private readonly CellValueWriter _writer;
    private readonly CellWriteRules _rules;

    public ClosedXmlTemplateEngine(IOptions<ExcelReportOptions> options)
    {
        _rules = CellWriteRules.From(options.Value);
        _writer = new CellValueWriter(_rules);
    }

    public TemplatePlan Analyse(byte[] template)
    {
        using var workbook = Open(template);
        return new TemplateParser().Analyse(workbook);
    }

    private static XLWorkbook Open(byte[] template)
    {
        return new XLWorkbook(new MemoryStream(template, writable: false));
    }

    // ---- render ------------------------------------------------------------------------------------------------------

    public void Render(byte[] template, TemplatePlan plan, ResolvedModel model, RenderSettings settings, Stream output,
        CancellationToken cancellationToken)
    {
        using var workbook = Build(template, plan, model, settings, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        workbook.SaveAs(output);
    }

    public XLWorkbook Build(byte[] template, TemplatePlan plan, ResolvedModel model, RenderSettings settings,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var workbook = Open(template);
        try
        {
            foreach (var sheetPlan in plan.Sheets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RenderSheet(workbook.Worksheet(sheetPlan.Name), sheetPlan, model, cancellationToken);
            }
            Scrub(workbook, settings);
            return workbook;
        }
        catch
        {
            workbook.Dispose();
            throw;
        }
    }

    // The workbook is sent to someone else: nothing about the person or the machine that made the template goes with it.
    private static void Scrub(XLWorkbook workbook, RenderSettings settings)
    {
        var p = workbook.Properties;
        p.Author = GeneratedBy;
        p.LastModifiedBy = GeneratedBy;
        p.Title = settings.DocumentTitle is null ? "" : new string(settings.DocumentTitle.Where(c => !char.IsControl(c)).ToArray());
        p.Subject = p.Category = p.Keywords = p.Comments = p.Status = p.Company = p.Manager = "";
        p.Created = p.Modified = DateTime.UtcNow;

        foreach (var property in workbook.CustomProperties.ToList()) workbook.CustomProperties.Delete(property.Name);
        foreach (var sheet in workbook.Worksheets)
            foreach (var cell in sheet.CellsUsed(XLCellsUsedOptions.Comments).Where(c => c.HasComment))
                cell.GetComment().Author = GeneratedBy;

        workbook.CalculateMode = XLCalculateMode.Auto;
        workbook.FullCalculationOnLoad = true;                 // Excel calculates when the file is opened
        if (settings.EvaluateFormulas) workbook.RecalculateAllFormulas();
    }

    private void RenderSheet(IXLWorksheet sheet, SheetPlan plan, ResolvedModel model, CancellationToken ct)
    {
        var regions = plan.Regions;

        // How many rows each region adds or removes: n items of k rows replace its k template rows and 2 marker rows.
        var added = new int[regions.Count];
        var rowsAbove = new int[regions.Count];
        var running = 0;
        for (var j = 0; j < regions.Count; j++)
        {
            added[j] = model.ItemsOf(regions[j]).Count * regions[j].ItemRows - (regions[j].ItemRows + 2);
            rowsAbove[j] = running;
            running += added[j];
        }

        // Bottom-up, so that the rows of a region still to do are where the template says they are.
        for (var j = regions.Count - 1; j >= 0; j--)
        {
            ct.ThrowIfCancellationRequested();
            Expand(sheet, plan, regions[j], model.ItemsOf(regions[j]).Count, ct);
        }

        int Map(int templateRow)
        {
            var shift = 0;
            for (var j = 0; j < regions.Count && regions[j].EndRow < templateRow; j++) shift += added[j];
            return templateRow + shift;
        }

        // Cells outside any region.
        var done = 0;
        foreach (var cell in plan.Scalars)
        {
            if (++done % CheckEvery == 0) ct.ThrowIfCancellationRequested();
            Fill(sheet.Cell(Map(cell.Row), cell.Column), cell, model.Root, item: null, model.Lenient);
        }

        // Cells in the rows of each item.
        for (var j = 0; j < regions.Count; j++)
        {
            var region = regions[j];
            var items = model.ItemsOf(region);
            var first = region.StartRow + rowsAbove[j];
            var k = region.ItemRows;
            for (var i = 0; i < items.Count; i++)
            {
                if (i % CheckEvery == 0) ct.ThrowIfCancellationRequested();
                foreach (var cell in region.Cells)
                    Fill(sheet.Cell(first + i * k + (cell.Row - region.StartRow - 1), cell.Column), cell, model.Root, items[i], model.Lenient);
            }
        }
    }

    // ---- regions -----------------------------------------------------------------------------------------------------

    private static void Expand(IXLWorksheet sheet, SheetPlan sheetPlan, RegionPlan region, int count, CancellationToken ct)
    {
        int start = region.StartRow, k = region.ItemRows, columns = region.Columns;

        if (count == 0)
        {
            sheet.Rows(start, region.EndRow).Delete();
            return;
        }

        // The markers go first, while the sheet is still small: deleting a row in a big sheet shifts every row below it.
        sheet.Rows(region.EndRow, region.EndRow).Delete();
        sheet.Rows(start, start).Delete();
        if (count == 1) return;

        // What the template row of an item looks like, read once.
        var styles = new IXLStyle?[k, columns];
        var values = new XLCellValue?[k, columns];
        var formulas = new string?[k, columns];
        var heights = new double?[k];
        var placeholder = new bool[k, columns];
        foreach (var cell in region.Cells) placeholder[cell.Row - start - 1, cell.Column - 1] = true;

        for (var j = 0; j < k; j++)
        {
            var height = sheet.Row(start + j).Height;
            heights[j] = Math.Abs(height - sheet.RowHeight) > 0.01 ? height : null;
            for (var c = 1; c <= columns; c++)
            {
                var template = sheet.Cell(start + j, c);
                if (template.IsEmpty(XLCellsUsedOptions.All)) continue;
                styles[j, c - 1] = template.Style;
                if (placeholder[j, c - 1]) continue;
                if (template.HasFormula) formulas[j, c - 1] = template.FormulaR1C1;
                else if (!template.IsEmpty(XLCellsUsedOptions.Contents)) values[j, c - 1] = template.Value;
            }
        }

        var extra = (count - 1) * k;
        sheet.Row(start + k - 1).InsertRowsBelow(extra);

        for (var i = 1; i < count; i++)
        {
            if (i % CheckEvery == 0) ct.ThrowIfCancellationRequested();
            for (var j = 0; j < k; j++)
            {
                var row = start + i * k + j;
                if (heights[j] is { } height) sheet.Row(row).Height = height;
                for (var c = 1; c <= columns; c++)
                {
                    if (styles[j, c - 1] is not { } style) continue;
                    var cell = sheet.Cell(row, c);
                    cell.Style = style;
                    if (formulas[j, c - 1] is { } formula) cell.FormulaR1C1 = formula;
                    else if (values[j, c - 1] is { } value) cell.Value = value;
                }
            }
        }

        var lastRow = start + count * k - 1;
        WidenFormulas(sheet, sheetPlan, start, start + k - 1, lastRow);
        WidenConditionalFormats(sheet, start, start + k - 1, lastRow);
    }

    // A formula that adds up the template rows (SUM(B5:B5)) must add up every generated row. Formulas inside the block are
    // left alone: they are copies of the template's, adjusted to their own row.
    private static void WidenFormulas(IXLWorksheet sheet, SheetPlan plan, int from, int to, int newTo)
    {
        var pattern = new Regex(
            $@"(?<!['A-Za-z0-9_.$!])(?<qualifier>(?:'(?:[^']|'')+'|[A-Za-z0-9_.]+)!)?(?<first>\$?[A-Z]{{1,3}})\$?{from}:(?<second>\$?[A-Z]{{1,3}})\$?{to}(?![0-9])",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        string Rewrite(Match m)
        {
            if (m.Groups["qualifier"].Success)
            {
                var name = m.Groups["qualifier"].Value.TrimEnd('!').Trim('\'').Replace("''", "'");
                if (!string.Equals(name, sheet.Name, StringComparison.OrdinalIgnoreCase)) return m.Value;   // another sheet's rows
            }
            return $"{m.Groups["qualifier"].Value}{m.Groups["first"].Value}{from}:{m.Groups["second"].Value}{newTo}";
        }

        void Widen(IXLRange? range)
        {
            if (range is null) return;
            foreach (var cell in range.CellsUsed(XLCellsUsedOptions.Contents).Where(c => c.HasFormula).ToList())
            {
                var formula = cell.FormulaA1;
                var widened = pattern.Replace(formula, Rewrite);
                if (!ReferenceEquals(widened, formula) && widened != formula) cell.FormulaA1 = widened;
            }
        }

        var columns = Math.Max(1, plan.Columns);
        if (from > 1) Widen(sheet.Range(1, 1, from - 1, columns));
        var last = sheet.LastRowUsed(XLCellsUsedOptions.All)?.RowNumber() ?? 0;
        if (last > newTo) Widen(sheet.Range(newTo + 1, 1, last, columns));
    }

    // One conditional format that applied to the template rows applies to every row of the block.
    private static void WidenConditionalFormats(IXLWorksheet sheet, int from, int to, int newTo)
    {
        foreach (var format in sheet.ConditionalFormats.ToList())
        {
            var ranges = format.Ranges.Select(r => r.RangeAddress).ToList();
            if (ranges.Count == 0) continue;
            var touchesTemplate = ranges.Any(a => a.LastAddress.RowNumber >= from && a.FirstAddress.RowNumber <= to);
            var insideBlock = ranges.All(a => a.FirstAddress.RowNumber >= from && a.LastAddress.RowNumber <= newTo);
            if (!touchesTemplate || !insideBlock) continue;

            var widened = ranges
                .Select(a => sheet.Range(from, a.FirstAddress.ColumnNumber, newTo, a.LastAddress.ColumnNumber))
                .ToList();
            format.Ranges.RemoveAll();
            foreach (var range in widened) format.Ranges.Add(range);
        }
    }

    // ---- values ------------------------------------------------------------------------------------------------------

    private void Fill(IXLCell cell, CellPlan plan, object? root, object? item, bool lenient)
    {
        if (plan.WholeCell)
        {
            var value = Resolve((HolePart)plan.Parts[0], plan, root, item, lenient);
            // JSON has no dates, so one arrives as text. In a cell the designer formatted as a date it is meant as one.
            if (plan.Hint == SampleHint.Date && value is string iso && TryIsoDate(iso, out var date)) value = date;
            _writer.Write(cell, value);
            if (plan.Format is not null && value is not null) cell.Style.NumberFormat.Format = plan.Format;
            return;
        }

        var text = new StringBuilder();
        foreach (var part in plan.Parts)
        {
            if (part is LiteralPart literal) text.Append(literal.Text);
            else text.Append(TextOf(Resolve((HolePart)part, plan, root, item, lenient), plan));
        }
        _writer.Write(cell, text.ToString());
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}(?:[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d{1,7})?)?(?<zone>Z|[+-]\d{2}:\d{2})?)?$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex IsoDate();

    // Only ISO 8601 (2026-12-13, 2026-12-13T14:30:00, with Z or an offset): a text such as 03/05/2026 is never guessed at.
    private static bool TryIsoDate(string text, out object date)
    {
        date = text;
        var match = IsoDate().Match(text);
        if (!match.Success) return false;
        if (match.Groups["zone"].Success)
        {
            if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var withOffset)) return false;
            date = withOffset;        // the writer applies the DateTimeOffset policy
            return true;
        }
        if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) return false;
        date = local;
        return true;
    }

    private static object? Resolve(HolePart hole, CellPlan plan, object? root, object? item, bool lenient)
    {
        if (ModelAccessor.TryGet(hole.FromItem ? item : root, hole.Path, out var value, out var missing)) return value;
        if (lenient) return null;
        throw new ReportModelException($"The model has no value named '{missing}' for {hole.Source} (cell {plan.Address}).");
    }

    // Placeholders inside longer text: numbers and dates are written the same way for everyone, not in the server's culture.
    private string TextOf(object? value, CellPlan plan) => value switch
    {
        null => "",
        string s => s,
        char c => c.ToString(),
        bool b => b ? "TRUE" : "FALSE",
        Enum e => e.ToString(),
        Guid g => g.ToString(),
        decimal d => d.ToString(CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        sbyte or byte or short or ushort or int or uint or long or ulong => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        DateTime dt => DateText(dt),
        DateTimeOffset dto => DateText(_rules.DateTimeOffset == DateTimeOffsetPolicy.ConvertToUtc ? dto.UtcDateTime : dto.DateTime),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
        TimeSpan t => t.ToString("c", CultureInfo.InvariantCulture),
        _ => throw new ReportModelException(
            $"The value for a placeholder in cell {plan.Address} is of a type that cannot be written as text ({value.GetType().Name})."),
    };

    private static string DateText(DateTime value) =>
        value.TimeOfDay == TimeSpan.Zero
            ? value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
