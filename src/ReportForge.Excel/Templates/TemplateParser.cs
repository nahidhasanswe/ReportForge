using System.Text.RegularExpressions;
using ClosedXML.Excel;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>
/// Reads a template once and records where its placeholders and repeating regions are, so that a render does not look at
/// every cell again. Everything wrong with the template is collected and reported together, with cell addresses.
/// </summary>
internal sealed partial class TemplateParser
{
    // A reference to a cell or range of another sheet, such as Lines!B5 or 'My Sheet'!$B$5:$C$9.
    [GeneratedRegex(@"(?:'(?<quoted>(?:[^']|'')+)'|(?<plain>[A-Za-z0-9_.]+))!\$?[A-Z]{1,3}\$?(?<from>[0-9]+)(?::\$?[A-Z]{1,3}\$?(?<to>[0-9]+))?",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex SheetReference();

    private sealed record Found(IXLCell Cell, List<Token> Tokens);
    private sealed record Marker(int Row, int Column, bool IsStart, string[] Path, string Address);

    public TemplatePlan Analyse(XLWorkbook workbook)
    {
        var problems = new List<ReportTemplateProblem>();
        var sheets = new List<SheetPlan>();
        var inventory = new List<PlaceholderInfo>();
        var nextRegion = 0;

        foreach (var sheet in workbook.Worksheets)
            sheets.Add(AnalyseSheet(sheet, problems, inventory, ref nextRegion));

        CheckReferencesBetweenSheets(workbook, sheets, problems);
        if (problems.Count > 0) throw new ReportTemplateException(problems);
        return new TemplatePlan(sheets, inventory);
    }

    /// <summary>Whether a number format shows dates or numbers, judged outside quoted text and [brackets].</summary>
    internal static SampleHint HintOf(string? format)
    {
        if (string.IsNullOrWhiteSpace(format) || format.Equals("General", StringComparison.OrdinalIgnoreCase) || format == "@")
            return SampleHint.Text;

        var inQuotes = false;
        var inBrackets = false;
        var plain = new System.Text.StringBuilder();
        foreach (var c in format)
        {
            if (c == '"') inQuotes = !inQuotes;
            else if (inQuotes) continue;
            else if (c == '[') inBrackets = true;
            else if (c == ']') inBrackets = false;
            else if (!inBrackets) plain.Append(char.ToLowerInvariant(c));
        }
        var text = plain.ToString();
        if (text.AsSpan().IndexOfAny("ymdhs") >= 0 && !text.Contains("e+") && !text.Contains("e-")) return SampleHint.Date;
        return text.AsSpan().IndexOfAny("0#?") >= 0 ? SampleHint.Number : SampleHint.Text;
    }

    private static string Address(IXLCell cell) => cell.Address.ToString(XLReferenceStyle.A1, includeSheet: true);

    private static SheetPlan AnalyseSheet(
        IXLWorksheet sheet, List<ReportTemplateProblem> problems, List<PlaceholderInfo> inventory, ref int nextRegion)
    {
        // 1. Cut every cell with a placeholder into tokens.
        var found = new List<Found>();
        foreach (var cell in sheet.CellsUsed(XLCellsUsedOptions.Contents))
        {
            if (cell.HasFormula)
            {
                if (cell.FormulaA1.Contains("{{", StringComparison.Ordinal))
                    problems.Add(new(Address(cell), "Placeholders cannot be used inside a formula."));
                continue;
            }
            if (cell.DataType != XLDataType.Text) continue;
            var text = cell.GetString();
            if (!text.Contains("{{", StringComparison.Ordinal)) continue;

            if (!TemplateGrammar.TryScan(text, out var tokens, out var error))
            {
                problems.Add(new(Address(cell), error!));
                continue;
            }
            found.Add(new Found(cell, tokens));
        }

        // 2. Markers must be alone in their cell, in column A.
        var markers = new List<Marker>();
        var cells = new List<Found>();
        foreach (var item in found)
        {
            var marker = item.Tokens.OfType<MarkerToken>().FirstOrDefault();
            if (marker is null) { cells.Add(item); continue; }

            var alone = item.Tokens.All(t => t is MarkerToken || t is LiteralToken { Text: var s } && string.IsNullOrWhiteSpace(s))
                        && item.Tokens.OfType<MarkerToken>().Count() == 1;
            if (!alone) problems.Add(new(Address(item.Cell), $"The region marker {marker.Source} must be the only thing in its cell."));
            else if (item.Cell.Address.ColumnNumber != 1) problems.Add(new(Address(item.Cell), $"The region marker {marker.Source} must be in column A."));
            else markers.Add(new Marker(item.Cell.Address.RowNumber, 1, marker.IsStart, marker.Path, Address(item.Cell)));
        }

        // 3. Pair the markers into regions.
        var spans = PairMarkers(sheet, markers, problems);

        // 4. Rows of a marker hold nothing else; regions hold nothing the engine cannot repeat.
        foreach (var span in spans) CheckRegion(sheet, span, problems);

        // 5. Sort the cells into the ones outside any region and the ones in a region's rows.
        var lastRow = sheet.LastRowUsed(XLCellsUsedOptions.All)?.RowNumber() ?? 0;
        var columns = sheet.LastColumnUsed(XLCellsUsedOptions.All)?.ColumnNumber() ?? 1;
        var regionCells = spans.ToDictionary(s => s, _ => new List<CellPlan>());
        var scalars = new List<CellPlan>();

        foreach (var item in cells)
        {
            var row = item.Cell.Address.RowNumber;
            var address = Address(item.Cell);
            var inRegion = spans.FirstOrDefault(s => row >= s.Start && row <= s.End);

            if (inRegion is not null && (row == inRegion.Start || row == inRegion.End))
            {
                problems.Add(new(address, "The rows with the region markers cannot hold anything else."));
                continue;
            }

            var plan = PlanCell(item, address, inRegion, problems, inventory);
            if (plan is null) continue;
            if (inRegion is null) scalars.Add(plan); else regionCells[inRegion].Add(plan);
        }

        var regions = new List<RegionPlan>();
        foreach (var span in spans)
            regions.Add(new RegionPlan(nextRegion++, sheet.Name, span.Path, span.Start, span.End, columns, regionCells[span]));
        return new SheetPlan(sheet.Name, lastRow, columns, scalars, regions);
    }

    private sealed record Span(string[] Path, int Start, int End, string Address);

    private static List<Span> PairMarkers(IXLWorksheet sheet, List<Marker> markers, List<ReportTemplateProblem> problems)
    {
        var spans = new List<Span>();
        Marker? open = null;
        foreach (var marker in markers.OrderBy(m => m.Row))
        {
            var name = string.Join('.', marker.Path);
            if (marker.IsStart)
            {
                if (open is not null)
                    problems.Add(new(marker.Address, $"The region '{name}' starts inside the region '{string.Join('.', open.Path)}'. Regions cannot be nested."));
                else open = marker;
            }
            else if (open is null)
                problems.Add(new(marker.Address, $"The region end {{{{/{name}}}}} has no matching start."));
            else if (!open.Path.SequenceEqual(marker.Path, StringComparer.Ordinal))
            {
                problems.Add(new(marker.Address, $"The region end {{{{/{name}}}}} does not match the start {{{{#{string.Join('.', open.Path)}}}}} at {open.Address}."));
                open = null;
            }
            else
            {
                if (marker.Row - open.Row < 2)
                    problems.Add(new(open.Address, $"The region '{name}' has no row between its markers."));
                else spans.Add(new Span(open.Path, open.Row, marker.Row, open.Address));
                open = null;
            }
        }
        if (open is not null)
            problems.Add(new(open.Address, $"The region '{string.Join('.', open.Path)}' is never closed."));
        return spans;
    }

    private static void CheckRegion(IXLWorksheet sheet, Span span, List<ReportTemplateProblem> problems)
    {
        var name = string.Join('.', span.Path);

        foreach (var row in new[] { span.Start, span.End })
        {
            var extra = sheet.Row(row).CellsUsed(XLCellsUsedOptions.Contents).Count(c => c.Address.ColumnNumber != 1);
            if (extra > 0) problems.Add(new($"{sheet.Name}!A{row}", $"The rows with the markers of the region '{name}' cannot hold anything else."));
        }

        foreach (var merged in sheet.MergedRanges)
        {
            var a = merged.RangeAddress;
            if (a.LastAddress.RowNumber >= span.Start && a.FirstAddress.RowNumber <= span.End)
                problems.Add(new($"{sheet.Name}!{a}", $"Merged cells inside the repeating region '{name}' are not supported."));
        }

        foreach (var validation in sheet.DataValidations)
            foreach (var range in validation.Ranges)
                if (range.RangeAddress.LastAddress.RowNumber >= span.Start && range.RangeAddress.FirstAddress.RowNumber <= span.End)
                    problems.Add(new($"{sheet.Name}!{range.RangeAddress}", $"Data validation inside the repeating region '{name}' is not supported."));

        foreach (var table in sheet.Tables)
        {
            var a = table.RangeAddress;
            if (a.LastAddress.RowNumber >= span.Start && a.FirstAddress.RowNumber <= span.End)
                problems.Add(new($"{sheet.Name}!{a}", $"A table that overlaps the repeating region '{name}' is not supported."));
        }
    }

    private static CellPlan? PlanCell(
        Found item, string address, Span? region, List<ReportTemplateProblem> problems, List<PlaceholderInfo> inventory)
    {
        var parts = new List<Part>();
        string? format = null;
        var ok = true;
        var whole = item.Tokens.Count == 1 && item.Tokens[0] is HoleToken;

        foreach (var token in item.Tokens)
        {
            switch (token)
            {
                case LiteralToken literal:
                    parts.Add(new LiteralPart(literal.Text));
                    break;

                case HoleToken hole:
                    if (hole.Format is not null)
                    {
                        if (!whole)
                        {
                            problems.Add(new(address, $"{hole.Source} has a format, which is only allowed when it is the whole cell."));
                            ok = false;
                        }
                        format = hole.Format;
                    }

                    var (path, fromItem, kind) = Classify(hole, region);
                    if (hole.Path.Length == 0 && region is null)
                    {
                        problems.Add(new(address, "{{.}} can only be used inside a repeating region."));
                        ok = false;
                    }
                    parts.Add(new HolePart(path, fromItem, hole.Source));
                    inventory.Add(new PlaceholderInfo(item.Cell.Worksheet.Name, address,
                        hole.Path.Length == 0 ? "." : string.Join('.', hole.Path), kind,
                        region is null ? null : string.Join('.', region.Path)));
                    break;
            }
        }

        return ok ? new CellPlan(item.Cell.Address.RowNumber, item.Cell.Address.ColumnNumber, address, parts, format, whole, whole ? HintOf(format ?? item.Cell.Style.NumberFormat.Format) : SampleHint.Text) : null;
    }

    // Inside {{#Items}}, a name that starts with Items. is a field of the current item; anything else is read from the model.
    private static (string[] Path, bool FromItem, PlaceholderKind Kind) Classify(HoleToken hole, Span? region)
    {
        if (region is null) return (hole.Path, false, PlaceholderKind.Value);
        if (hole.Path.Length == 0) return ([], true, PlaceholderKind.Item);
        if (hole.Path.Length > region.Path.Length && hole.Path.AsSpan(0, region.Path.Length).SequenceEqual(region.Path))
            return (hole.Path[region.Path.Length..], true, PlaceholderKind.ItemField);
        return (hole.Path, false, PlaceholderKind.Value);
    }

    // A formula on another sheet that points into the rows of a repeating region would point at the wrong rows after the
    // region grows. Refusing it is better than a total that is silently wrong.
    private static void CheckReferencesBetweenSheets(XLWorkbook workbook, List<SheetPlan> sheets, List<ReportTemplateProblem> problems)
    {
        var withRegions = sheets.Where(s => s.Regions.Count > 0).ToList();
        if (withRegions.Count == 0) return;

        foreach (var sheet in workbook.Worksheets)
        {
            foreach (var cell in sheet.CellsUsed(XLCellsUsedOptions.Contents).Where(c => c.HasFormula))
            {
                foreach (Match match in SheetReference().Matches(cell.FormulaA1))
                {
                    var target = match.Groups["quoted"].Success ? match.Groups["quoted"].Value.Replace("''", "'") : match.Groups["plain"].Value;
                    if (string.Equals(target, sheet.Name, StringComparison.OrdinalIgnoreCase)) continue;
                    var other = withRegions.FirstOrDefault(s => string.Equals(s.Name, target, StringComparison.OrdinalIgnoreCase));
                    if (other is null) continue;

                    var from = int.Parse(match.Groups["from"].Value);
                    var to = match.Groups["to"].Success ? int.Parse(match.Groups["to"].Value) : from;
                    var hit = other.Regions.FirstOrDefault(r => Math.Max(from, to) >= r.StartRow && Math.Min(from, to) <= r.EndRow);
                    if (hit is not null)
                        problems.Add(new(Address(cell),
                            $"The formula refers to rows of the repeating region '{hit.Name}' on the sheet '{other.Name}', which change size. Put the formula on that sheet."));
                }
            }
        }
    }
}
