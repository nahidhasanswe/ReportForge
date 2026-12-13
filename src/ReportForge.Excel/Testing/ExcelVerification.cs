using System.IO.Compression;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>What CI and the studio's strict check both ask of an Excel report, in one place.</summary>
internal static partial class ExcelVerification
{
    private const int MostFindings = 100;

    /// <summary>
    /// Every placeholder resolved, no sample member left unused, no error cells, a valid file with no external content,
    /// and the template's own loose ends. <paramref name="resolved"/> was bound under <c>Exact</c>.
    /// </summary>
    public static (List<Finding> Findings, byte[] Output) Check(
        ExcelReportEngine engine, PreparedTemplate template, ResolvedModel resolved, CancellationToken ct)
    {
        var report = ModelInspector.Inspect(template, resolved, findUnused: true);
        var findings = new List<Finding>(report.Findings);
        findings.AddRange(report.UnusedMembers.Select(name =>
            new Finding("error", "unused-json-member", null, $"The sample has '{name}', which no placeholder reads.")));

        using var workbook = engine.TemplateEngine.Build(template.Bytes, template.Plan, resolved, new RenderSettings(false, null), ct);
        var errors = 0;
        var formulas = new List<string>();
        foreach (var cell in workbook.Worksheets.SelectMany(s => s.CellsUsed(XLCellsUsedOptions.Contents)).Where(c => c.HasFormula))
        {
            ct.ThrowIfCancellationRequested();
            formulas.Add(cell.FormulaA1);
            if (errors >= MostFindings) continue;
            try
            {
                if (cell.Value.IsError)
                {
                    errors++;
                    findings.Add(new Finding("error", "formula-error", cell.Address.ToString(XLReferenceStyle.A1, true),
                        $"The formula gives {ErrorText(cell.Value.GetError())}."));
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                errors++;
                findings.Add(new Finding("warning", "formula-not-calculated", cell.Address.ToString(XLReferenceStyle.A1, true),
                    "The formula could not be calculated here, so Excel will calculate it when the file is opened."));
            }
        }
        LintNames(workbook, formulas, findings);

        using var file = new LimitedMemoryStream(engine.Limits.MaxOutputBytes);
        workbook.SaveAs(file);
        var output = file.ToArray();
        findings.AddRange(CheckFile(output));
        return (findings.Take(MostFindings).ToList(), output);
    }

    /// <summary>The file as a file: valid by the schema, and with nothing in it that runs or fetches.</summary>
    public static List<Finding> CheckFile(byte[] output)
    {
        var findings = new List<Finding>();
        try
        {
            using var stream = new MemoryStream(output);
            using var document = SpreadsheetDocument.Open(stream, false);
            foreach (var error in new OpenXmlValidator().Validate(document).Take(20))
                // The error's own description can quote cell content, so only where and what kind are given.
                findings.Add(new Finding("error", "invalid-file", null, $"The file is not valid ({error.ErrorType}) in {error.Part?.Uri}."));
        }
        catch (Exception e) when (e is OpenXmlPackageException or IOException or InvalidDataException)
        {
            findings.Add(new Finding("error", "invalid-file", null, "The result could not be opened as an Excel file."));
        }
        findings.AddRange(ExternalContent(output));
        return findings;
    }

    // As Excel shows them, not as the enum is named.
    private static string ErrorText(XLError error) => error switch
    {
        XLError.DivisionByZero => "#DIV/0!",
        XLError.NameNotRecognized => "#NAME?",
        XLError.NoValueAvailable => "#N/A",
        XLError.NullValue => "#NULL!",
        XLError.NumberInvalid => "#NUM!",
        XLError.CellReference => "#REF!",
        XLError.IncompatibleValue => "#VALUE!",
        _ => error.ToString(),
    };

    // A name nothing refers to is a leftover; Excel's own names (print areas and the like) start with "_xlnm".
    private static void LintNames(XLWorkbook workbook, List<string> formulas, List<Finding> findings)
    {
        var names = workbook.DefinedNames.Concat(workbook.Worksheets.SelectMany(s => s.DefinedNames))
            .Select(n => n.Name).Where(n => !n.StartsWith("_xlnm", StringComparison.OrdinalIgnoreCase)).Distinct();
        foreach (var name in names)
        {
            var word = new Regex($@"(?<![\w.]){Regex.Escape(name)}(?![\w.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1));
            if (!formulas.Any(f => word.IsMatch(f)))
                findings.Add(new Finding("warning", "unused-defined-name", null, $"The name '{name}' is defined but no formula uses it."));
        }
    }

    // A report is a document, not a program or a link to somewhere else: nothing here should make Excel fetch or run anything.
    internal static IEnumerable<Finding> ExternalContent(byte[] output)
    {
        using var zip = new ZipArchive(new MemoryStream(output), ZipArchiveMode.Read);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            if (name.StartsWith("xl/externalLinks/", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("xl/embeddings/", StringComparison.OrdinalIgnoreCase)
                || name.Contains("vbaProject", StringComparison.OrdinalIgnoreCase)
                || name.Contains("oleObject", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("xl/activeX/", StringComparison.OrdinalIgnoreCase))
                yield return new Finding("error", "external-part", null, $"The file contains '{name}', which a report must not.");
            else if (name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))
            {
                using var reader = new StreamReader(entry.Open());
                foreach (Match link in ExternalRelationship().Matches(reader.ReadToEnd()))
                    if (!link.Value.Contains("/hyperlink\"", StringComparison.OrdinalIgnoreCase))
                        yield return new Finding("error", "external-part", null, $"'{name}' points outside the file.");
            }
        }
    }

    [GeneratedRegex("<Relationship\\b[^>]*TargetMode=\"External\"[^>]*>", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ExternalRelationship();
}
