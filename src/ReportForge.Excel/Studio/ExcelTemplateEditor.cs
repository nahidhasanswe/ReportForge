using System.Text.RegularExpressions;
using AspNet.Core.ReportForge.Preview;
using AspNet.Core.ReportForge.Testing;
using ClosedXML.Excel;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>
/// Reads and changes Excel templates for assistants (the MCP tools). Every write is checked like an upload in the studio:
/// the workbook goes through the template inspector and the placeholder parser before anything reaches the disk, and a
/// change carries the version the caller read, so a file that changed meanwhile is never overwritten.
/// </summary>
internal sealed partial class ExcelTemplateEditor(ExcelReportEngine engine, StudioFileService files) : IReportFormatEditor
{
    private const int MostEdits = 200;
    private const int LongestText = 32_767;
    private const int LongestFormula = 8_192;
    private const int MostCells = 500;
    private const int MostSheets = 20;
    private const int ShownText = 200;

    private static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04];

    public ReportFormat Format => ReportFormat.Excel;

    public long MaxTemplateBytes => engine.Limits.MaxTemplateBytes;

    // Functions that reach out of the workbook or run something: a template is opened by people, so these are not written by a tool.
    [GeneratedRegex(@"\b(WEBSERVICE|HYPERLINK|CALL|REGISTER|REGISTER\.ID|EXEC|RTD|FILTERXML|SHELL|DDE)\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex ForbiddenFunction();

    public async Task<object> ReadAsync(ReportDescriptor report, CancellationToken cancellationToken)
    {
        var bytes = engine.Templates.ReadRaw(report.RelativePath, null);
        return await engine.RunAsync("read", null, _ =>
        {
            var prepared = engine.Templates.Prepare(report.RelativePath, bytes);       // inspected before it is opened
            using var workbook = new XLWorkbook(new MemoryStream(prepared.Bytes, writable: false));
            var left = MostCells;
            var sheets = new List<object>();
            foreach (var sheet in workbook.Worksheets.Take(MostSheets))
            {
                var cells = new List<object>();
                foreach (var cell in sheet.CellsUsed(XLCellsUsedOptions.Contents))
                {
                    if (left-- <= 0) break;
                    cells.Add(cell.HasFormula
                        ? new { cell = cell.Address.ToStringRelative(), formula = "=" + cell.FormulaA1 }
                        : (object)new { cell = cell.Address.ToStringRelative(), text = Shorten(cell.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)) });
                }
                sheets.Add(new { name = sheet.Name, hidden = sheet.Visibility != XLWorksheetVisibility.Visible, cells });
            }
            return (object)new
            {
                path = report.RelativePath, version = StudioFileService.VersionOf(bytes), sheets,
                shortened = left <= 0 || workbook.Worksheets.Count > MostSheets,
                placeholders = prepared.Plan.Placeholders.Count, regions = prepared.Plan.RegionCount,
            };
        }, cancellationToken);
    }

    public async Task<object> EditAsync(ReportDescriptor report, string version, IReadOnlyList<CellEdit> edits, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(version)) throw new ReportTemplateException("Give the version from read_excel_template.");
        CheckEdits(edits);
        var path = report.RelativePath;
        var bytes = engine.Templates.ReadRaw(path, null);
        if (StudioFileService.VersionOf(bytes) != version)
            throw new StudioFileException(409, $"'{path}' changed since it was read. Read it again before editing.", StudioFileService.VersionOf(bytes));

        var edited = await engine.RunAsync("edit", null, _ =>
        {
            var prepared = engine.Templates.Prepare(path, bytes);
            using var workbook = new XLWorkbook(new MemoryStream(prepared.Bytes, writable: false));
            foreach (var edit in edits) Apply(workbook, edit);
            using var output = new MemoryStream();
            workbook.SaveAs(output);
            return output.ToArray();
        }, cancellationToken);

        return await SaveAsync(path, edited, version, "edited", cancellationToken);
    }

    public async Task<object> UploadAsync(string path, byte[] content, string? version, CancellationToken cancellationToken)
    {
        if (content.Length < ZipSignature.Length || !content.AsSpan(0, ZipSignature.Length).SequenceEqual(ZipSignature))
            throw new ReportTemplateException(TemplatePackageInspector.NotAZipReason(content));
        var replacing = !string.IsNullOrEmpty(version);
        return await SaveAsync(path, content, replacing ? version : null, replacing ? "replaced" : "uploaded", cancellationToken);
    }

    /// <summary>Templates in folders or with names starting with _ or . are never reports, so none is written there.</summary>
    internal static void CheckPlace(string path)
    {
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(part => part.StartsWith('_') || part.StartsWith('.')) || (parts.Length > 0 && parts[^1].StartsWith("~$", StringComparison.Ordinal)))
            throw new ReportTemplateException($"'{path}' is not a place for a report: names that start with _ or . are not reports.");
    }

    private async Task<object> SaveAsync(string path, byte[] content, string? expectedVersion, string action, CancellationToken cancellationToken)
    {
        CheckPlace(path);
        PreparedTemplate? prepared = null;
        var saved = await files.SaveTemplateAsync(path, content, expectedVersion,
            async (bytes, token) => prepared = await engine.RunAsync("write", null, _ => engine.Templates.Prepare(path, bytes), token),
            cancellationToken);
        return new
        {
            path = saved.Path, version = saved.Version, action,
            placeholders = prepared!.Plan.Placeholders.Count, regions = prepared.Plan.RegionCount,
        };
    }

    private static void CheckEdits(IReadOnlyList<CellEdit> edits)
    {
        if (edits.Count == 0) throw new ReportTemplateException("Give at least one edit.");
        if (edits.Count > MostEdits) throw new ReportTemplateException($"At most {MostEdits} edits at a time.");
        foreach (var edit in edits)
        {
            var given = (edit.Value is not null ? 1 : 0) + (edit.Formula is not null ? 1 : 0) + (edit.Clear ? 1 : 0);
            if (given != 1) throw new ReportTemplateException($"{Where(edit)}: give exactly one of value, formula or clear.");
            if (string.IsNullOrWhiteSpace(edit.Sheet)) throw new ReportTemplateException($"{Where(edit)}: name the sheet.");
            if (!XLHelper.IsValidA1Address(edit.Cell)) throw new ReportTemplateException($"{Where(edit)}: '{edit.Cell}' is not a cell address such as B2.");
            if (edit.Value is { Length: > LongestText }) throw new ReportTemplateException($"{Where(edit)}: text is longer than {LongestText:N0} characters.");
            if (edit.Formula is { } formula)
            {
                if (formula.Length > LongestFormula) throw new ReportTemplateException($"{Where(edit)}: the formula is longer than {LongestFormula:N0} characters.");
                if (formula.Contains('[') || formula.Contains("://", StringComparison.Ordinal) || formula.Contains('\\') || ForbiddenFunction().IsMatch(formula))
                    throw new ReportTemplateException($"{Where(edit)}: the formula refers outside the workbook or calls a function that does, which a template may not.");
            }
        }
    }

    private static void Apply(XLWorkbook workbook, CellEdit edit)
    {
        if (!workbook.Worksheets.TryGetWorksheet(edit.Sheet, out var sheet))
            throw new ReportTemplateException($"{Where(edit)}: there is no sheet '{edit.Sheet}'.");
        var cell = sheet.Cell(edit.Cell);
        if (edit.Clear) cell.Clear(XLClearOptions.Contents);
        else if (edit.Formula is { } formula) cell.FormulaA1 = formula.TrimStart('=');
        else cell.Value = edit.Value!;                  // text stays text, even when it starts with =
    }

    private static string Where(CellEdit edit) => $"{edit.Sheet}!{edit.Cell}";

    private static string Shorten(string text) => text.Length <= ShownText ? text : text[..ShownText] + "…";
}
