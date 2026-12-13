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

    private static string Describe(Finding f) => f.Cell is null ? f.Message : $"{f.Cell}: {f.Message}";
}
