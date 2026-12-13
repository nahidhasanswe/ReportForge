using AspNet.Core.ReportForge.Security;
using AspNet.Core.ReportForge.Testing;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>Lets <see cref="ReportVerifier"/> check Excel reports: strict binding, the shared checks, and the golden file.</summary>
internal sealed class ExcelFormatVerifier(ExcelReportEngine engine, ReportPathResolver paths) : IReportFormatVerifier
{
    public ReportFormat Format => ReportFormat.Excel;

    public async Task<FormatVerification> VerifyAsync(
        ReportDescriptor report, string json, string? tenant, ReportVerifierOptions options, CancellationToken cancellationToken)
    {
        if (engine.IsStreamingExport(report.RelativePath, tenant)) return await VerifyExportAsync(report, json, tenant, cancellationToken);

        // The same limits, slots and timeout as production: a report that only passes without them is not verified.
        var render = new ExcelRenderOptions { Tenant = tenant, JsonBinding = JsonModelBinding.Exact };
        var (findings, output) = await engine.RunAsync("verify", null, ct =>
            engine.WithModel(report.RelativePath, null, json, render, JsonModelBinding.Exact, ct,
                (template, resolved) => ExcelVerification.Check(engine, template, resolved, ct)),
            cancellationToken);

        var errors = findings.Where(f => f.Severity == "error").Select(Describe).ToList();
        var warnings = findings.Where(f => f.Severity != "error").Select(Describe).ToList();

        if (options.CompareGoldenFiles && errors.Count == 0)
        {
            var expected = Path.Combine(paths.Root, report.RelativePath[..^".xlsx".Length] + ".expected.xlsx");
            if (!File.Exists(expected))
                errors.Add($"There is no {Path.GetFileName(expected)} to compare with.");
            else
                errors.AddRange(ExcelGolden.Compare(output, await File.ReadAllBytesAsync(expected, cancellationToken))
                    .Select(d => "Differs from the expected workbook: " + d));
        }
        return new FormatVerification(errors, warnings);
    }

    // A streaming export: the sample is a JSON array of rows. It is exported as in production, and the file checked as a file.
    private async Task<FormatVerification> VerifyExportAsync(ReportDescriptor report, string json, string? tenant, CancellationToken ct)
    {
        System.Text.Json.JsonDocument document;
        try { document = System.Text.Json.JsonDocument.Parse(json); }
        catch (System.Text.Json.JsonException) { return new FormatVerification(["The sample is not valid JSON."], []); }
        using (document)
        {
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array)
                return new FormatVerification(["A streaming export's sample is a JSON array of rows."], []);
            async IAsyncEnumerable<System.Text.Json.JsonElement> Rows()
            {
                foreach (var row in document.RootElement.EnumerateArray()) { await Task.Yield(); yield return row; }
            }
            using var output = new MemoryStream();
            await ((IExcelExportEngine)engine).ExportAsync(report.RelativePath, Rows(), output, new ExcelRenderOptions { Tenant = tenant }, ct);
            var findings = ExcelVerification.CheckFile(output.ToArray());
            return new FormatVerification(findings.Where(f => f.Severity == "error").Select(Describe).ToList(),
                findings.Where(f => f.Severity != "error").Select(Describe).ToList());
        }
    }

    private static string Describe(Finding f) => f.Cell is null ? f.Message : $"{f.Cell}: {f.Message}";
}
