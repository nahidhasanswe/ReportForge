using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using AspNet.Core.ReportForge.Security;
using AspNet.Core.ReportForge.Testing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace AspNet.Core.ReportForge.Mcp;

/// <summary>The tools. Only edit_excel_cells and upload_excel_template write, and only when writes are switched on; an assistant edits other files itself.</summary>
[McpServerToolType]
internal sealed class ReportTools(
    IHttpContextAccessor http, IReportCatalog catalog, IReportEngine engine, ReportPathResolver paths,
    IServiceProvider services, IReportUserAccessor user, ILogger<ReportTools> logger)
{
    private const int MaxText = 50_000;
    private const int MaxPages = 20;

    [McpServerTool(Name = "list_reports", ReadOnly = true)]
    [Description("Lists the reports, their format (html for Razor reports, which can be printed to PDF, or excel for .xlsx templates), layouts and sample data files, relative to the reports folder.")]
    public object ListReports()
    {
        Guard();
        return new
        {
            reportsFolder = paths.Root,
            reports = catalog.GetReports().Select(r => new { path = r.RelativePath, format = r.Format.ToString().ToLowerInvariant(), layout = r.Layout, sample = r.SampleJsonPath }),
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
        NotExcel(report);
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
        NotExcel(report);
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

    [McpServerTool(Name = "render_excel", ReadOnly = true)]
    [Description("Renders an Excel (.xlsx) report under the usual limits and describes the workbook: sheets, sizes, merged ranges, formulas and the first rows as text. " +
        "The workbook itself is not returned: this server stores no files, so download it from the preview studio to open it in Excel.")]
    public Task<object> RenderExcel(
        [Description("Report path from list_reports, ending in .xlsx.")] string report,
        [Description("Data as JSON. Default: the report's sample file.")] string? json = null,
        [Description("Tenant key, if any.")] string? tenant = null,
        CancellationToken cancellationToken = default) => Run(async () =>
    {
        var found = Find(report);
        if (found.Format != ReportFormat.Excel) throw new McpException($"'{report}' is not an Excel report. Use render_html or render_pdf.");
        var summary = services.GetServices<IReportFormatSummary>().FirstOrDefault(s => s.Format == ReportFormat.Excel)
            ?? throw new McpException("Excel reports need the Excel package: call AddExcelReports().");
        return await summary.DescribeAsync(found, await Data(report, json, cancellationToken), EffectiveTenant(tenant), cancellationToken);
    });

    [McpServerTool(Name = "verify_reports", ReadOnly = true)]
    [Description("Renders every report with its sample data and reports errors, warnings and missing files. Excel reports are checked under strict binding, " +
        "for error cells, file validity and external content.")]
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
            if (ex is ReportCompilationException or ReportModelException or ReportExcelException or Preview.StudioFileException) throw new McpException($"{ex.GetType().Name}: {ex.Message}");
            logger.LogWarning(ex, "MCP tool {Tool} failed.", name);
            throw new McpException(http.HttpContext?.RequestServices.GetService(typeof(Microsoft.Extensions.Hosting.IHostEnvironment)) is Microsoft.Extensions.Hosting.IHostEnvironment { EnvironmentName: "Development" }
                ? $"{ex.GetType().Name}: {ex.Message}"
                : "The tool failed. See the server log.");
        }
    }

    [McpServerTool(Name = "read_excel_template", ReadOnly = true)]
    [Description("Reads an Excel (.xlsx) template as it is on disk: its sheets, the cells that have content (text, or the formula), the placeholder count, " +
        "and the version to give edit_excel_cells. Shows up to 500 cells. Works without the write switches.")]
    public Task<object> ReadExcelTemplate(
        [Description("Report path from list_reports, ending in .xlsx.")] string report,
        CancellationToken cancellationToken = default) => Run(async () =>
    {
        var found = Find(report);
        if (found.Format != ReportFormat.Excel) throw new McpException($"'{report}' is not an Excel report.");
        return await Editor().ReadAsync(found, cancellationToken);
    });

    [McpServerTool(Name = "edit_excel_cells", ReadOnly = false, Destructive = true, Idempotent = false)]
    [Description("Changes cells of an Excel template and saves it, only if the result passes the usual template checks; otherwise nothing is written and the problems are returned. " +
        "Needs the version from read_excel_template: if the file changed since, the edit is refused. Each edit gives a sheet, a cell and exactly one of value (text, kept as text even if it starts with =), " +
        "formula, or clear. A placeholder is text such as {{Customer}}. At most 200 edits. Saving rewrites the workbook, so parts the engine cannot keep (as in every render) are dropped. " +
        "Needs writes switched on (AllowWrites, StudioAllowEditing, Development).")]
    public Task<object> EditExcelCells(
        [Description("Report path from list_reports, ending in .xlsx.")] string report,
        [Description("The version from read_excel_template.")] string version,
        [Description("The changes: [{\"sheet\":\"Summary\",\"cell\":\"B2\",\"value\":\"{{Customer}}\"}], or formula, or clear:true.")] CellEdit[] edits,
        CancellationToken cancellationToken = default) => Run(async () =>
    {
        GuardWrite();
        var found = Find(report);
        if (found.Format != ReportFormat.Excel) throw new McpException($"'{report}' is not an Excel report.");
        var result = await Editor().EditAsync(found, version, edits ?? [], cancellationToken);
        logger.LogInformation("MCP edit_excel_cells: {UserId} edited {Path} ({Count} edits)", user.UserId ?? "anonymous", found.RelativePath, edits?.Length ?? 0);
        return result;
    });

    [McpServerTool(Name = "upload_excel_template", ReadOnly = false, Destructive = true, Idempotent = false)]
    [Description("Saves an .xlsx workbook, given as base64, as a new Excel template, or over an existing one when a version from read_excel_template is given. " +
        "A new path that already exists is refused. The workbook must pass the usual template checks (no macros, links to other files, embedded objects) or nothing is written. " +
        "Needs writes switched on (AllowWrites, StudioAllowEditing, Development).")]
    public Task<object> UploadExcelTemplate(
        [Description("Where it goes, relative to the reports folder, ending in .xlsx.")] string path,
        [Description("The workbook's bytes, base64.")] string contentBase64,
        [Description("The version from read_excel_template to replace that template; leave out for a new one.")] string? version = null,
        CancellationToken cancellationToken = default) => Run(async () =>
    {
        GuardWrite();
        var editor = Editor();
        // Refused on length before it is decoded.
        if (contentBase64 is null || contentBase64.Length > editor.MaxTemplateBytes / 3 * 4 + 8)
            throw new McpException($"The workbook is larger than the {editor.MaxTemplateBytes:N0} bytes allowed for a template.");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(contentBase64); }
        catch (FormatException) { throw new McpException("contentBase64 is not valid base64."); }
        // Replacing is for a listed Excel report; adding must not be a way to overwrite anything else.
        if (!string.IsNullOrEmpty(version)) Find(path);
        var result = await editor.UploadAsync(path, bytes, version, cancellationToken);
        logger.LogInformation("MCP upload_excel_template: {UserId} saved {Path}", user.UserId ?? "anonymous", path);
        return result;
    });

    private IReportFormatEditor Editor() => services.GetServices<IReportFormatEditor>().FirstOrDefault(e => e.Format == ReportFormat.Excel)
        ?? throw new McpException("Excel reports need the Excel package: call AddExcelReports().");

    // Writing files needs three switches and a caller without a tenant; AllowOutsideDevelopment never opens it.
    private void GuardWrite()
    {
        if (!services.GetRequiredService<IOptions<ReportForgeMcpOptions>>().Value.AllowWrites)
            throw new McpException("Writing is off. Set ReportForgeMcpOptions.AllowWrites to true (Development only).");
        if (!services.GetRequiredService<IOptions<ReportForgeOptions>>().Value.StudioAllowEditing)
            throw new McpException("Writing is off. Set ReportForgeOptions.StudioAllowEditing to true (Development only).");
        if (!services.GetRequiredService<IHostEnvironment>().IsDevelopment())
            throw new McpException("Templates can be changed through MCP only in the Development environment.");
        if (user.Tenant is not null)
            throw new McpException("Templates are shared by all tenants: a user with a tenant cannot change them.");
    }

    // Only what the catalog lists.
    private ReportDescriptor Find(string report) => catalog.GetReports().FirstOrDefault(r => r.RelativePath == report)
        ?? throw new McpException($"There is no report '{report}'. Use list_reports.");

    private void NotExcel(string report)
    {
        if (catalog.GetReports().FirstOrDefault(r => r.RelativePath == report)?.Format == ReportFormat.Excel)
            throw new McpException($"'{report}' is an Excel report. Use render_excel.");
    }

    private async Task<string> Data(string report, string? json, CancellationToken cancellationToken)
    {
        var found = Find(report);
        if (json is not null) return json;
        return found.SampleJsonPath is { } sample
            ? await File.ReadAllTextAsync(Path.Combine(paths.Root, sample), cancellationToken)
            : "{}";
    }

    private static string Shorten(string text, int length) =>
        text.Length <= length ? text : text[..length] + "\n… (shortened)";
}
