using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using AspNet.Core.ReportForge.Assets;
using AspNet.Core.ReportForge.Security;

namespace AspNet.Core.ReportForge.Testing;

/// <summary>What <see cref="ReportVerifier"/> checks.</summary>
public sealed class ReportVerifierOptions
{
    /// <summary>A report without <c>{name}.sample.json</c> fails; otherwise it is listed as skipped, which is not a pass: a run that skips everything fails.</summary>
    public bool RequireSampleData { get; set; } = true;

    /// <summary>A reference to a stylesheet, image, font or script that is not there fails the report.</summary>
    public bool CheckAssets { get; set; } = true;

    /// <summary>Also produces each PDF. Needs a converter and, for Playwright, an installed Chromium.</summary>
    public bool RenderPdf { get; set; }

    /// <summary>
    /// Excel only: also compares each workbook with <c>{name}.expected.xlsx</c> beside the template (cell values, formulas and
    /// number formats, not timestamps), so that a change to a template shows up as a difference. A report without that file fails.
    /// Save the file from the studio's download, check it, and commit it.
    /// </summary>
    public bool CompareGoldenFiles { get; set; }

    /// <summary>Tenants to check in addition to the shared reports.</summary>
    public IList<string> Tenants { get; } = [];

    /// <summary>Limits the check to some reports, by relative path.</summary>
    public Func<string, bool>? Filter { get; set; }
}

/// <summary>The outcome for one report and tenant.</summary>
/// <param name="ReportPath">The report.</param>
/// <param name="Tenant">Null for the shared report.</param>
public sealed record ReportCheck(string ReportPath, string? Tenant)
{
    /// <summary>Why it failed, or null.</summary>
    public string? Error { get; init; }

    /// <summary>Referenced files that were not found.</summary>
    public IReadOnlyList<string> MissingAssets { get; init; } = [];

    /// <summary>Referenced files that are there but are of a type reports cannot load.</summary>
    public IReadOnlyList<string> UnservedAssets { get; init; } = [];

    /// <summary>Things worth a look that do not fail the report, such as a defined name that nothing uses.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>It was not rendered, for lack of sample data.</summary>
    public bool Skipped { get; init; }

    /// <summary>
    /// No error and every referenced file can be loaded. A skipped check has nothing wrong, but nothing was
    /// checked either; see <see cref="Skipped"/>.
    /// </summary>
    public bool Succeeded => Error is null && MissingAssets.Count == 0 && UnservedAssets.Count == 0;
}

/// <summary>The outcome of a run.</summary>
/// <param name="Reports">One entry per report and tenant.</param>
public sealed record ReportVerificationResult(IReadOnlyList<ReportCheck> Reports)
{
    /// <summary>
    /// At least one report was rendered and none failed. Skipped reports are not passes: a run that skipped
    /// everything has checked nothing.
    /// </summary>
    public bool Succeeded => Reports.Any(r => !r.Skipped) && Reports.All(r => r.Succeeded);

    /// <summary>Throws with every problem listed, which fails a test of any framework.</summary>
    /// <exception cref="ReportVerificationException">Something failed, or there were no reports.</exception>
    public void EnsureSucceeded()
    {
        if (!Succeeded) throw new ReportVerificationException(ToString());
    }

    /// <summary>A readable summary.</summary>
    public override string ToString()
    {
        // No reports usually means a wrong folder, which must not look like success.
        if (Reports.Count == 0) return "No reports were found. Check ReportsDirectory and the filter.";

        var skipped = Reports.Count(r => r.Skipped);
        var text = new StringBuilder($"{Reports.Count(r => r.Succeeded && !r.Skipped)} of {Reports.Count} report checks passed");
        if (skipped > 0) text.Append($", {skipped} skipped");
        text.Append('.');
        if (Reports.All(r => r.Skipped)) text.Append(" No report was rendered: every one was skipped for lack of sample data.");
        foreach (var check in Reports.Where(r => !r.Succeeded || r.Skipped || r.Warnings.Count > 0))
        {
            text.AppendLine().Append("- ").Append(check.ReportPath);
            if (check.Tenant is not null) text.Append(" [").Append(check.Tenant).Append(']');
            if (check.Skipped) text.Append(": skipped, no sample data");
            if (check.Warnings.Count > 0) text.Append(" (warnings: ").AppendJoin("; ", check.Warnings).Append(')');
            if (check.Error is not null) text.Append(": ").Append(check.Error);
            if (check.MissingAssets.Count > 0) text.Append(": missing ").AppendJoin(", ", check.MissingAssets);
            if (check.UnservedAssets.Count > 0)
                text.Append(": file type not served ").AppendJoin(", ", check.UnservedAssets);
        }
        return text.ToString();
    }
}

/// <summary>Reports did not pass verification.</summary>
public sealed class ReportVerificationException(string message) : Exception(message);

/// <summary>
/// Renders every report with its sample data, for a test that runs in CI:
/// <c>(await ReportVerifier.VerifyAsync(app.Services)).EnsureSucceeded();</c>
/// </summary>
public static class ReportVerifier
{
    /// <summary>Checks the reports of an application that has called <c>AddReportForge</c>.</summary>
    public static async Task<ReportVerificationResult> VerifyAsync(
        IServiceProvider services, ReportVerifierOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        options ??= new();

        var engine = services.GetRequiredService<IReportEngine>();
        var paths = services.GetRequiredService<ReportPathResolver>();
        var assets = services.GetRequiredService<IReportAssetProvider>();
        var formats = services.GetServices<IReportFormatVerifier>().ToList();
        var checks = new List<ReportCheck>();

        foreach (var report in services.GetRequiredService<IReportCatalog>().GetReports())
        {
            if (options.Filter?.Invoke(report.RelativePath) == false) continue;
            foreach (var tenant in options.Tenants.Prepend(null!))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var check = new ReportCheck(report.RelativePath, tenant);
                if (report.SampleJsonPath is not { } sample)
                {
                    checks.Add(options.RequireSampleData
                        ? check with { Error = "There is no sample data." }
                        : check with { Skipped = true });
                    continue;
                }

                try
                {
                    var json = await File.ReadAllTextAsync(Path.Combine(paths.Root, sample), cancellationToken);
                    if (report.Format != ReportFormat.Html)
                    {
                        // Not a Razor report: its own format checks it, and PDF, assets and HTML do not apply.
                        var verifier = formats.FirstOrDefault(v => v.Format == report.Format);
                        if (verifier is null)
                            check = check with { Error = $"No verifier for {report.Format} reports is registered. Call AddExcelReports()." };
                        else
                        {
                            var found = await verifier.VerifyAsync(report, json, tenant, options, cancellationToken);
                            check = check with
                            {
                                Error = found.Errors.Count == 0 ? null : string.Join(" ", found.Errors),
                                Warnings = found.Warnings,
                            };
                        }
                        checks.Add(check);
                        continue;
                    }
                    // Exact: a sample with a wrong column name must fail here, not print a 0 in production.
                    var html = await engine.RenderHtmlFromJsonAsync(report.RelativePath, json,
                        new RenderOptions { Tenant = tenant, InlineLocalAssets = false, JsonBinding = JsonModelBinding.Exact },
                        cancellationToken);

                    if (options.CheckAssets)
                    {
                        var notFound = NotLoaded(assets, html, report.RelativePath, tenant)
                            .ToLookup(path => !ReportAssetProvider.Serves(path) && IsThere(paths.Root, path, tenant));
                        check = check with { MissingAssets = [.. notFound[false]], UnservedAssets = [.. notFound[true]] };
                    }
                    if (options.RenderPdf)
                        await engine.RenderPdfFromJsonAsync(report.RelativePath, json,
                            new PdfRenderOptions { Tenant = tenant, JsonBinding = JsonModelBinding.Exact }, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    check = check with { Error = ex.Message };
                }
                checks.Add(check);
            }
        }
        return new ReportVerificationResult(checks);
    }

    private static bool IsThere(string root, string path, string? tenant) =>
        File.Exists(Path.Combine(root, path))
        || (tenant is not null && File.Exists(Path.Combine(root, Security.Tenants.PathFor(tenant, path))));

    private static List<string> NotLoaded(IReportAssetProvider assets, string html, string reportPath, string? tenant)
    {
        var recorder = new Recorder(assets);
        // The files are only looked up, not read into the document.
        new AssetInliner(recorder, NullLogger<AssetInliner>.Instance).Inline(html, reportPath, tenant, _ => "found", lookUpSprites: true);
        return [.. recorder.Missing.Distinct().Order(StringComparer.Ordinal)];
    }

    private sealed class Recorder(IReportAssetProvider inner) : IReportAssetProvider
    {
        public List<string> Missing { get; } = [];

        public ReportAsset? Find(string relativePath, string? tenant = null)
        {
            var asset = inner.Find(relativePath, tenant);
            if (asset is null) Missing.Add(relativePath);
            return asset;
        }
    }
}
