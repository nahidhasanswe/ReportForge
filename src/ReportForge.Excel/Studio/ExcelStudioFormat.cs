using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using AspNet.Core.ReportForge.Preview;
using ClosedXML.Excel;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>
/// The studio for Excel reports: an approximate preview, a contract panel, a download and a strict check. It goes through
/// the same engine, slots and limits as production, and its endpoints are on the studio's group, behind its access checks.
/// </summary>
internal sealed partial class ExcelStudioFormat(ExcelReportEngine engine, ILoggerFactory logs, IHostEnvironment environment) : IStudioFormat
{
    private readonly ILogger _logger = logs.CreateLogger("AspNet.Core.ReportForge.Studio");
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _inFlight = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _checking = new(1, 1);

    public ReportFormat Format => ReportFormat.Excel;

    public void Map(RouteGroupBuilder group)
    {
        group.MapPost("/api/excel/download", DownloadAsync);
        group.MapPost("/api/excel/check", CheckAsync);
        group.MapPost("/api/excel/sample", SampleAsync);
        group.MapPost("/api/excel/upload", UploadAsync);
        group.MapGet("/api/excel/template", TemplateAsync);
    }

    private static ExcelRenderOptions Options(RenderRequest request, JsonModelBinding binding) =>
        new() { Tenant = request.Tenant, JsonBinding = binding };

    private static string JsonOf(RenderRequest request) => string.IsNullOrWhiteSpace(request.Json) ? "{}" : request.Json;

    private ReportDescriptor? Find(HttpContext http, string? report) =>
        http.RequestServices.GetService(typeof(IReportCatalog)) is IReportCatalog catalog
            ? catalog.GetReports().FirstOrDefault(r => r.RelativePath == report && r.Format == ReportFormat.Excel)
            : null;

    // ---- preview -----------------------------------------------------------------------------------------------------

    private sealed record Built(WorkbookPreview Preview, ModelReport Report, Dictionary<string, long> SheetRows, ResolvedModel Model, string Version);

    public async Task<IResult> PreviewAsync(RenderRequest request, ReportDescriptor report, HttpContext http)
    {
        // A newer request for the same report replaces the one in flight: its answer would be out of date.
        var key = report.RelativePath + "|" + request.Tenant;
        using var mine = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        if (_inFlight.TryGetValue(key, out var previous)) previous.Cancel();
        _inFlight[key] = mine;

        var timer = Stopwatch.StartNew();
        try
        {
            var o = engine.Options;
            var built = await engine.RunAsync("preview", null, ct =>
                engine.WithModel(report.RelativePath, null, JsonOf(request), Options(request, JsonModelBinding.Lenient),
                    JsonModelBinding.Lenient, ct, (template, resolved) =>
                    {
                        var modelReport = ModelInspector.Inspect(template, resolved, findUnused: true);
                        using var workbook = engine.TemplateEngine.Build(
                            template.Bytes, template.Plan, resolved.Truncated(o.StudioPreviewItems), new RenderSettings(false, null), ct);
                        var preview = WorkbookHtmlPreview.Build(workbook, o.StudioPreviewRows, o.StudioPreviewMaxBytes, template.Bytes);
                        return new Built(preview, modelReport, SheetRowsOf(template.Plan, resolved), resolved, StudioFileService.VersionOf(template.Bytes));
                    }),
                mine.Token);

            var sheets = built.Preview.Sheets.Select(s => new
            {
                name = s.Name, hidden = s.Hidden,
                rows = built.SheetRows.GetValueOrDefault(s.Name, s.Rows), shownRows = s.ShownRows, cols = s.Columns,
                truncated = s.Truncated || built.SheetRows.GetValueOrDefault(s.Name, s.Rows) > s.Rows,
                html = s.Html, notes = s.Notes,
            }).ToList();

            return Results.Json(new
            {
                format = "excel",
                // What a replacing upload must name, so that a change made on disk meanwhile is noticed.
                version = built.Version,
                css = built.Preview.Css,
                sheets,
                contract = new
                {
                    placeholders = built.Report.Placeholders.Select(p => new { path = p.Path, cell = p.Cell, target = p.Target, kind = p.Kind, region = p.Region, resolved = p.Resolved }),
                    unusedJsonMembers = built.Report.UnusedMembers,
                    regions = built.Report.Regions.Select(r => new { name = r.Name, sheet = r.Sheet, rows = r.Rows, items = r.Items }),
                },
                problems = built.Report.Findings.Select(f => new { severity = f.Severity, code = f.Code, cell = f.Cell, message = f.Message }),
                stats = new
                {
                    ms = timer.ElapsedMilliseconds, cells = built.Model.Cells,
                    outputBytes = built.Preview.Sheets.Sum(s => (long)s.Html.Length),
                },
            });
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            return Results.Empty;
        }
        catch (OperationCanceledException)
        {
            return Failure("superseded", "A newer preview replaced this one.", StatusCodes.Status409Conflict);
        }
        catch (Exception e)
        {
            // The file's own version, so that a template that fails to preview can still be replaced.
            return Describe(e, report, VersionOnDisk(report, request.Tenant));
        }
        finally
        {
            _inFlight.TryRemove(new KeyValuePair<string, CancellationTokenSource>(key, mine));
        }
    }

    // What the whole sheet will have, from the counts, when the preview built only the first items of each list.
    private static Dictionary<string, long> SheetRowsOf(TemplatePlan plan, ResolvedModel model) =>
        plan.Sheets.ToDictionary(sheet => sheet.Name, sheet => sheet.LastRow + sheet.Regions.Sum(region =>
            (long)model.ItemsOf(region).Count * region.ItemRows - (region.ItemRows + 2)));

    // ---- download ----------------------------------------------------------------------------------------------------

    private async Task<IResult> DownloadAsync(RenderRequest request, HttpContext http)
    {
        if (Find(http, request.Report) is not { } report) return NotAReport(request.Report);
        try
        {
            // The same path and limits as production, not the shortened preview.
            var bytes = await engine.RenderExcelFromJsonAsync(
                report.RelativePath, JsonOf(request), Options(request, JsonModelBinding.Lenient), http.RequestAborted);

            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(bytes, ReportFormats.ExcelContentType, SafeFileName(report.DisplayName) + ".xlsx");
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            return Results.Empty;
        }
        catch (Exception e)
        {
            return Describe(e, report);
        }
    }

    // A name from the file system, made safe for a header: no path separators, quotes or control characters.
    internal static string SafeFileName(string name)
    {
        var safe = new string(name.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' ? c : '_').ToArray()).Trim(' ', '.');
        return safe.Length == 0 ? "report" : safe.Length > 100 ? safe[..100] : safe;
    }

    // ---- strict check ------------------------------------------------------------------------------------------------

    private async Task<IResult> CheckAsync(RenderRequest request, HttpContext http)
    {
        if (Find(http, request.Report) is not { } report) return NotAReport(request.Report);
        if (!await _checking.WaitAsync(0, http.RequestAborted))
            return Failure("busy", "A check is already running. Try again when it has finished.", StatusCodes.Status429TooManyRequests);

        try
        {
            var timer = Stopwatch.StartNew();
            var (findings, cells, bytes) = await engine.RunAsync("check", null, ct =>
                engine.WithModel(report.RelativePath, null, JsonOf(request), Options(request, JsonModelBinding.Exact),
                    JsonModelBinding.Exact, ct, (template, resolved) => Verify(template, resolved, ct)),
                http.RequestAborted);

            return Results.Json(new
            {
                ok = findings.All(f => f.Severity != "error"),
                findings = findings.Select(f => new { severity = f.Severity, code = f.Code, cell = f.Cell, message = f.Message }),
                stats = new { ms = timer.ElapsedMilliseconds, cells, outputBytes = bytes },
            });
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            return Results.Empty;
        }
        catch (Exception e)
        {
            return Describe(e, report);
        }
        finally
        {
            _checking.Release();
        }
    }

    private (List<Finding> Findings, long Cells, long Bytes) Verify(PreparedTemplate template, ResolvedModel resolved, CancellationToken ct)
    {
        var result = ExcelVerification.Check(engine, template, resolved, ct);
        return (result.Findings, resolved.Cells, result.Output.Length);
    }

    // ---- sample ------------------------------------------------------------------------------------------------------

    private async Task<IResult> SampleAsync(RenderRequest request, HttpContext http)
    {
        if (Find(http, request.Report) is not { } report) return NotAReport(request.Report);
        try
        {
            // Only the template is read, so this needs no render slot.
            var template = await Task.Run(() => engine.Templates.Get(report.RelativePath, request.Tenant), http.RequestAborted);
            return Results.Json(new { json = SampleBuilder.Build(template.Plan, request.Json) });
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            return Results.Empty;
        }
        catch (Exception e)
        {
            return Describe(e, report);
        }
    }

    // ---- errors ------------------------------------------------------------------------------------------------------

    private static IResult NotAReport(string? report) => Failure("not-found", $"'{report}' is not an Excel report.", StatusCodes.Status404NotFound);

    private static IResult Failure(string type, string message, int status, IReadOnlyList<ReportDiagnostic>? diagnostics = null) =>
        Results.Json(new StudioError(type, message, diagnostics), statusCode: status);

    private IResult Describe(Exception e, ReportDescriptor report, string? version = null)
    {
        IResult Failure(string type, string message, int status, IReadOnlyList<ReportDiagnostic>? diagnostics = null) =>
            Results.Json(new StudioError(type, message, diagnostics) { Version = version }, statusCode: status);

        switch (e)
        {
            case ReportTemplateException template:
                return Failure("template", "The template has problems.", StatusCodes.Status422UnprocessableEntity,
                    template.Problems.Select(p => new ReportDiagnostic(report.RelativePath, 0, 0, string.IsNullOrEmpty(p.Location) ? p.Message : $"{p.Location}: {p.Message}")).ToList());
            case ReportLimitExceededException limit:
                return Failure("limit", limit.Message, StatusCodes.Status422UnprocessableEntity);
            case ReportBusyException busy:
                return Failure("busy", busy.Message, StatusCodes.Status503ServiceUnavailable);
            case ReportNotFoundException:
                return NotAReport(report.RelativePath);
            case ReportModelException model:
                return Failure("model", model.Message, StatusCodes.Status422UnprocessableEntity);
            case ReportExcelException excel:
                _logger.LogWarning(excel, "Excel preview failed for {Report}.", report.RelativePath);
                return Failure("excel", excel.Message, StatusCodes.Status422UnprocessableEntity);
            case ReportException other:
                return Failure("runtime", other.Message, StatusCodes.Status422UnprocessableEntity);
            default:
                _logger.LogWarning(e, "Excel preview failed for {Report}.", report.RelativePath);
                return Failure("runtime",
                    environment.IsDevelopment() ? $"{e.GetType().Name}: {e.Message}" : "The report failed to render. See the server log.",
                    StatusCodes.Status422UnprocessableEntity);
        }
    }
}
