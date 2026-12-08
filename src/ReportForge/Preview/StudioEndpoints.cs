using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ReportForge.Assets;
using ReportForge.Compilation;
using ReportForge.Rendering;
using ReportForge.Security;

namespace ReportForge.Preview;

internal sealed record RenderRequest(string Report, string? Json, string? Format, bool EnableJavaScript);

internal sealed record SaveSampleRequest(string Report, string Json);

internal sealed record StudioError(string Type, string Message, IReadOnlyList<ReportDiagnostic>? Diagnostics = null);

internal static class StudioEndpoints
{
    private const int MaxSampleCharacters = 5 * 1024 * 1024;
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(15);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static readonly Lazy<string> Page = new(() =>
    {
        using var stream = typeof(StudioEndpoints).Assembly.GetManifestResourceStream("ReportForge.Studio.index.html")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static void Map(RouteGroupBuilder group, string path)
    {
        string BasePath(HttpContext http) => $"{http.Request.PathBase}{path.TrimEnd('/')}/";

        group.MapGet("/", (HttpContext http) => Index(http, BasePath(http)));
        group.MapGet("/api/reports", (IReportCatalog catalog) => Results.Json(catalog.GetReports()));
        group.MapGet("/api/sample", SampleAsync);
        group.MapPost("/api/render", (RenderRequest request, HttpContext http, IReportCatalog catalog, IReportEngine engine,
            IOptions<ReportForgeOptions> options, ReportPathResolver paths, ILoggerFactory logs) =>
            RenderAsync(request, BasePath(http) + "assets/", catalog, engine, options.Value, paths,
                logs.CreateLogger("ReportForge.Studio"), http.RequestAborted));
        group.MapPost("/api/save-sample", SaveSampleAsync);
        group.MapGet("/api/watch", (IReportCatalog catalog, IHostApplicationLifetime lifetime) =>
            new ChangeStream(catalog, lifetime));
        group.MapGet("/assets/{**file}", (string file, HttpContext http, ReportAssetProvider assets) =>
            Asset(file, http, assets, BasePath(http) + "assets/"));
    }

    private static IResult Index(HttpContext http, string basePath)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XFrameOptions = "SAMEORIGIN";
        return Results.Content(
            Page.Value.Replace("__BASE__", System.Net.WebUtility.HtmlEncode(basePath)), "text/html; charset=utf-8");
    }

    private static ReportDescriptor? Find(IReportCatalog catalog, string? report) =>
        catalog.GetReports().FirstOrDefault(r => r.RelativePath == report);

    private static IResult NotAReport(string? report) => Results.Json(
        new StudioError("not-found", $"'{report}' is not a report."), statusCode: StatusCodes.Status404NotFound);

    private static string SamplePathOf(ReportDescriptor report) => report.RelativePath[..^".cshtml".Length] + ".sample.json";

    private static async Task<IResult> SampleAsync(
        string report, IReportCatalog catalog, ReportPathResolver paths, CancellationToken cancellationToken)
    {
        if (Find(catalog, report) is not { } found) return NotAReport(report);

        var json = found.SampleJsonPath is { } sample
            ? await File.ReadAllTextAsync(Path.Combine(paths.Root, paths.Resolve(sample, ".sample.json")), cancellationToken)
            : null;
        return Results.Json(new { json, path = SamplePathOf(found) });
    }

    private static async Task<IResult> RenderAsync(
        RenderRequest request, string assetsBase, IReportCatalog catalog, IReportEngine engine,
        ReportForgeOptions options, ReportPathResolver paths, ILogger logger, CancellationToken cancellationToken)
    {
        if (Find(catalog, request.Report) is not { } report) return NotAReport(request.Report);

        var json = string.IsNullOrWhiteSpace(request.Json) ? "{}" : request.Json;
        try
        {
            if (request.Format == "pdf")
            {
                var pdf = await engine.RenderPdfFromJsonAsync(report.RelativePath, json,
                    new() { EnableJavaScript = request.EnableJavaScript }, cancellationToken);
                return Results.File(pdf, "application/pdf");
            }

            var html = await engine.RenderHtmlFromJsonAsync(report.RelativePath, json, cancellationToken);
            if (options.InjectPrintStyles) html = PrintStyles.Inject(html);
            return Results.Content(
                PreviewHtml.Prepare(html, assetsBase, report.RelativePath, options.AllowedHosts), "text/html; charset=utf-8");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Results.Empty;
        }
        catch (ReportCompilationException ex)
        {
            var diagnostics = ex.Diagnostics.Select(d => d with { File = Shorten(d.File, paths.Root) }).ToList();
            return Error("compile", "The template does not compile.", diagnostics);
        }
        catch (ReportModelException ex)
        {
            return Error("model", ex.Message);
        }
        catch (ReportPdfException ex)
        {
            logger.LogWarning(ex, "PDF preview failed for {Report}.", report.RelativePath);
            return Error("pdf", ex.Message);
        }
        catch (Exception ex)
        {
            // Anything thrown by template code, such as a missing property on a dynamic model.
            logger.LogWarning(ex, "Preview failed for {Report}.", report.RelativePath);
            return Error("runtime", $"{ex.GetType().Name}: {ex.Message}");
        }

        static IResult Error(string type, string message, IReadOnlyList<ReportDiagnostic>? diagnostics = null) =>
            Results.Json(new StudioError(type, message, diagnostics), statusCode: StatusCodes.Status422UnprocessableEntity);
    }

    private static string? Shorten(string? file, string root) => file?
        .Replace(root, "", StringComparison.OrdinalIgnoreCase)
        .Replace(RuntimeRazorTemplateCompiler.Prefix, "")
        .TrimStart('/', '\\');

    private static async Task<IResult> SaveSampleAsync(
        SaveSampleRequest request, IReportCatalog catalog, ReportPathResolver paths, CancellationToken cancellationToken)
    {
        if (Find(catalog, request.Report) is not { } report) return NotAReport(request.Report);
        if (request.Json is null || request.Json.Length > MaxSampleCharacters) return Invalid("The sample is empty or too large.");

        try
        {
            using var _ = JsonDocument.Parse(request.Json);
        }
        catch (JsonException ex)
        {
            return Invalid($"Invalid JSON at line {ex.LineNumber + 1}, position {ex.BytePositionInLine + 1}.");
        }

        string relative;
        try
        {
            relative = paths.Resolve(SamplePathOf(report), ".sample.json");
        }
        catch (ReportPathException ex)
        {
            return Invalid(ex.Message);
        }

        // Write beside the target and rename, so a reader never sees half a file.
        var target = Path.Combine(paths.Root, relative);
        var temporary = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, request.Json, cancellationToken);
            File.Move(temporary, target, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Invalid($"The sample could not be written: {ex.GetType().Name}.");
        }
        finally
        {
            File.Delete(temporary);
        }
        return Results.Json(new { path = relative });

        static IResult Invalid(string message) =>
            Results.Json(new StudioError("save", message), statusCode: StatusCodes.Status422UnprocessableEntity);
    }

    private static IResult Asset(string file, HttpContext http, ReportAssetProvider assets, string assetsBase)
    {
        if (assets.Find(file) is not { } asset) return Results.NotFound();

        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        // An SVG or script opened directly must not run as part of the host application.
        http.Response.Headers.ContentSecurityPolicy = "sandbox";

        return asset.ContentType.StartsWith("text/css", StringComparison.Ordinal)
            ? Results.Content(PreviewHtml.RewriteCss(File.ReadAllText(asset.FullPath), assetsBase), asset.ContentType)
            : Results.File(asset.FullPath, asset.ContentType);
    }

    /// <summary>Server-sent events: one <c>change</c> event per change set.</summary>
    private sealed class ChangeStream(IReportCatalog catalog, IHostApplicationLifetime lifetime) : IResult
    {
        public async Task ExecuteAsync(HttpContext http)
        {
            // End on shutdown too; otherwise an open studio tab would delay it.
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
            var response = http.Response;
            response.ContentType = "text/event-stream";
            response.Headers.CacheControl = "no-store";
            response.Headers["X-Accel-Buffering"] = "no";

            try
            {
                await using var changes = catalog.WatchAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                var next = changes.MoveNextAsync().AsTask(); // subscribes before the client is told it is connected
                try
                {
                    await Send(": connected\n\n");
                    while (true)
                    {
                        if (await Task.WhenAny(next, Task.Delay(Heartbeat, stop.Token)) != next)
                        {
                            stop.Token.ThrowIfCancellationRequested();
                            await Send(": keep-alive\n\n");
                            continue;
                        }
                        if (!await next) break;
                        await Send($"event: change\ndata: {JsonSerializer.Serialize(changes.Current, Web)}\n\n");
                        next = changes.MoveNextAsync().AsTask();
                    }
                }
                finally
                {
                    // An enumerator cannot be disposed while a move is pending.
                    await stop.CancelAsync();
                    await next.ContinueWith(t => t.Exception, TaskScheduler.Default);
                }
            }
            catch (OperationCanceledException)
            {
                // The tab closed or the application is stopping.
            }

            async Task Send(string text)
            {
                await response.WriteAsync(text, stop.Token);
                await response.Body.FlushAsync(stop.Token);
            }
        }
    }
}
