using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using AspNet.Core.ReportForge.Security;
using AspNet.Core.ReportForge.Testing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace AspNet.Core.ReportForge.Mcp;

/// <summary>The tools. None of them writes anything; an assistant edits the files itself.</summary>
[McpServerToolType]
internal sealed class ReportTools(
    IHttpContextAccessor http, IReportCatalog catalog, IReportEngine engine, ReportPathResolver paths,
    IServiceProvider services, IReportUserAccessor user, ILogger<ReportTools> logger)
{
    private const int MaxText = 50_000;
    private const int MaxPages = 20;

    [McpServerTool(Name = "list_reports", ReadOnly = true)]
    [Description("Lists the reports, their layouts and sample data files, relative to the reports folder.")]
    public object ListReports()
    {
        Guard();
        return new
        {
            reportsFolder = paths.Root,
            reports = catalog.GetReports().Select(r => new { path = r.RelativePath, layout = r.Layout, sample = r.SampleJsonPath }),
        };
    }

    [McpServerTool(Name = "render_html", ReadOnly = true)]
    [Description("Renders a report to HTML. Use it to check template errors quickly. It shows no page breaks.")]
    public Task<string> RenderHtml(
        [Description("Report path from list_reports.")] string report,
        [Description("Data as JSON. Default: the report's sample file.")] string? json = null,
        [Description("Tenant key, if any.")] string? tenant = null,
        CancellationToken cancellationToken = default) => Run(async () =>
    {
        var html = await engine.RenderHtmlFromJsonAsync(report, await Data(report, json, cancellationToken),
            new RenderOptions { Tenant = EffectiveTenant(tenant) }, cancellationToken);
        return Shorten(html, MaxText);
    });

    [McpServerTool(Name = "render_pdf", ReadOnly = true)]
    [Description("Prints a report and returns the page count, each page's size in millimetres and its text, to check page breaks.")]
    public Task<object> RenderPdf(
        [Description("Report path from list_reports.")] string report,
        [Description("Data as JSON. Default: the report's sample file.")] string? json = null,
        [Description("Tenant key, if any.")] string? tenant = null,
        CancellationToken cancellationToken = default) => Run<object>(async () =>
    {
        var pdf = await engine.RenderPdfFromJsonAsync(report, await Data(report, json, cancellationToken),
            new PdfRenderOptions { Tenant = EffectiveTenant(tenant) }, cancellationToken);
        using var document = PdfDocument.Open(pdf);
        return new
        {
            pageCount = document.NumberOfPages,
            pages = document.GetPages().Take(MaxPages).Select(page => new
            {
                number = page.Number,
                widthMm = Math.Round(page.Width * 25.4 / 72),
                heightMm = Math.Round(page.Height * 25.4 / 72),
                // PDF fonts join letters such as "fi" into one character; split them so text can be searched.
                text = Shorten(ContentOrderTextExtractor.GetText(page).Normalize(NormalizationForm.FormKC), MaxText / MaxPages),
            }).ToList(),
        };
    });

    [McpServerTool(Name = "verify_reports", ReadOnly = true)]
    [Description("Renders every report with its sample data and reports errors and missing files.")]
    public Task<string> VerifyReports(CancellationToken cancellationToken = default) => Run(async () =>
    {
        var result = await ReportVerifier.VerifyAsync(services, cancellationToken: cancellationToken);
        return result.ToString();
    });

    // The tools are registered with the application's MCP server, so another endpoint could offer them too.
    // They work only for requests that passed this package's own checks.
    private void Guard([CallerMemberName] string tool = "")
    {
        if (http.HttpContext?.Items.ContainsKey(ReportMcpGuard.Passed) != true)
            throw new McpException("Report tools work only through the endpoint mapped by MapReportForgeMcp.");
        Audit(tool);
    }

    /// <summary>Logs who is calling, so a shared endpoint can be audited.</summary>
    private void Audit(string tool) =>
        logger.LogInformation("MCP tool {Tool} called by {UserId} (tenant {Tenant})", tool, user.UserId ?? "anonymous", user.Tenant ?? "none");

    /// <summary>
    /// A signed-in user with a tenant renders for that tenant only: no tenant argument means theirs, and another
    /// tenant's is refused. Users without a tenant (including every caller in Development) may name any.
    /// </summary>
    private string? EffectiveTenant(string? requested)
    {
        if (user.Tenant is not { } own) return requested;
        if (requested is null || requested == own) return own;
        throw new McpException("This user may render only for their own tenant.");
    }

    /// <summary>Passes the reason for a failure on to the assistant, which is what it needs to fix the report.</summary>
    private async Task<T> Run<T>(Func<Task<T>> tool, [CallerMemberName] string name = "")
    {
        Guard(name);
        try
        {
            return await tool();
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or McpException))
        {
            // Template and data problems are what the assistant needs; anything else (paths, hosts, connection details) stays in the log.
            if (ex is ReportCompilationException or ReportModelException) throw new McpException($"{ex.GetType().Name}: {ex.Message}");
            logger.LogWarning(ex, "MCP tool {Tool} failed.", name);
            throw new McpException(http.HttpContext?.RequestServices.GetService(typeof(Microsoft.Extensions.Hosting.IHostEnvironment)) is Microsoft.Extensions.Hosting.IHostEnvironment { EnvironmentName: "Development" }
                ? $"{ex.GetType().Name}: {ex.Message}"
                : "The tool failed. See the server log.");
        }
    }

    private async Task<string> Data(string report, string? json, CancellationToken cancellationToken)
    {
        // Only what the catalog lists.
        var found = catalog.GetReports().FirstOrDefault(r => r.RelativePath == report)
            ?? throw new McpException($"There is no report '{report}'. Use list_reports.");
        if (json is not null) return json;
        return found.SampleJsonPath is { } sample
            ? await File.ReadAllTextAsync(Path.Combine(paths.Root, sample), cancellationToken)
            : "{}";
    }

    private static string Shorten(string text, int length) =>
        text.Length <= length ? text : text[..length] + "\n… (shortened)";
}
