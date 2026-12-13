using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AspNet.Core.ReportForge.Compilation;
using AspNet.Core.ReportForge.Discovery;
using AspNet.Core.ReportForge.Rendering;
using AspNet.Core.ReportForge.Security;

namespace AspNet.Core.ReportForge.Preview;

internal sealed record RenderRequest(string Report, string? Json, string? Format, bool EnableJavaScript, string? Tenant = null);

internal sealed record SaveSampleRequest(string Report, string Json, string? Version = null);

internal sealed record StudioError(string Type, string Message, IReadOnlyList<ReportDiagnostic>? Diagnostics = null)
{
    /// <summary>Version of the report file on disk, when a tool needs it to replace a file that failed to preview.</summary>
    public string? Version { get; init; }
}

/// <summary>Marks the studio page itself, which may load before sign-in once the studio has a policy.</summary>
internal sealed class StudioShellMarker
{
    public static readonly StudioShellMarker Instance = new();
}

internal static class StudioEndpoints
{
    private const int MaxSampleCharacters = 1024 * 1024;
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(15);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static readonly Lazy<string> Page = new(() =>
    {
        using var stream = typeof(StudioEndpoints).Assembly.GetManifestResourceStream("AspNet.Core.ReportForge.Studio.index.html")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static void Map(RouteGroupBuilder group, string path, IEnumerable<IStudioFormat>? formats = null)
    {
        string BasePath(HttpContext http) => $"{http.Request.PathBase}{path.TrimEnd('/')}/";

        group.MapGet("/", (HttpContext http, IHostEnvironment environment, IOptions<ReportForgeOptions> options) =>
            Index(http, BasePath(http), EditorEndpoints.IsEnabled(environment, options.Value)))
            // The page is static, so a signed-out browser can load it and show the sign-in dialog. Every API
            // route stays behind the policy and answers 401.
            .WithMetadata(StudioShellMarker.Instance)
            .AllowAnonymous();
        EditorEndpoints.Map(group);
        ProcedureEndpoints.Map(group);
        foreach (var format in formats ?? []) format.Map(group);
        group.MapGet("/api/reports", (IReportCatalog catalog) => Results.Json(catalog.GetReports().Select(r => new
        {
            r.RelativePath, r.DisplayName, r.Layout, r.SampleJsonPath,
            // As a word, so that the page does not depend on the enum's numbers.
            format = r.Format.ToString().ToLowerInvariant(),
        })));
        group.MapGet("/api/sample", SampleAsync);
        group.MapGet("/api/tenants", (ReportPathResolver paths) => Results.Json(TenantsOf(paths.Root)));
        group.MapPost("/api/render", (RenderRequest request, HttpContext http, IReportCatalog catalog, IReportEngine engine,
            IOptions<ReportForgeOptions> options, ReportPathResolver paths, ILoggerFactory logs, IHostEnvironment environment) =>
            Find(catalog, request.Report) is { Format: not ReportFormat.Html } other
                ? PreviewOther(request, other, http)
                : RenderAsync(request, AssetsBase(BasePath(http), request.Tenant), catalog, engine, options.Value, paths,
                logs.CreateLogger("AspNet.Core.ReportForge.Studio"), environment.IsDevelopment(), http.RequestAborted));
        group.MapPost("/api/save-sample", SaveSampleAsync);
        group.MapGet("/api/watch", (IReportCatalog catalog, IHostApplicationLifetime lifetime) =>
            new ChangeStream(catalog, lifetime));
        group.MapGet("/assets/{**file}", (string file, HttpContext http, IReportAssetProvider assets) =>
            Asset(file, http, assets, AssetsBase(BasePath(http), null), null));
        group.MapGet("/tenant-assets/{tenant}/{**file}",
            (string tenant, string file, HttpContext http, IReportAssetProvider assets) => Tenants.IsKey(tenant)
                ? Asset(file, http, assets, AssetsBase(BasePath(http), tenant), tenant)
                : Results.NotFound());
    }

    // A report that is not HTML is previewed by the package that renders it.
    private static Task<IResult> PreviewOther(RenderRequest request, ReportDescriptor report, HttpContext http) =>
        http.RequestServices.GetServices<IStudioFormat>().FirstOrDefault(f => f.Format == report.Format) is { } format
            ? format.PreviewAsync(request, report, http)
            : Task.FromResult(Results.Json(
                new StudioError("not-supported", $"The studio cannot preview {report.Format} reports here."),
                statusCode: StatusCodes.Status422UnprocessableEntity));

    // The tenant is part of the address, so that relative references from a stylesheet keep it.
    private static string AssetsBase(string basePath, string? tenant) =>
        string.IsNullOrEmpty(tenant) || !Tenants.IsKey(tenant) ? basePath + "assets/" : $"{basePath}tenant-assets/{tenant}/";

    private static List<string> TenantsOf(string root)
    {
        var folder = Path.Combine(root, Tenants.Folder);
        return Directory.Exists(folder)
            ? Directory.EnumerateDirectories(folder).Select(d => Path.GetFileName(d)).Where(Tenants.IsKey)
                .Order(StringComparer.OrdinalIgnoreCase).ToList()
            : [];
    }

    private static IResult Index(HttpContext http, string basePath, bool editing)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XFrameOptions = "SAMEORIGIN";
        http.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'self'";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        var page = Page.Value
            .Replace("__BASE__", System.Net.WebUtility.HtmlEncode(basePath))
            .Replace("__EDITING__", editing ? "true" : "false");
        return Results.Content(page, "text/html; charset=utf-8");
    }

    private static ReportDescriptor? Find(IReportCatalog catalog, string? report) =>
        catalog.GetReports().FirstOrDefault(r => r.RelativePath == report);

    private static IResult NotAReport(string? report) => Results.Json(
        new StudioError("not-found", $"'{report}' is not a report."), statusCode: StatusCodes.Status404NotFound);

    private static string SamplePathOf(ReportDescriptor report) => FileSystemReportCatalog.SamplePathOf(report.RelativePath);

    private static async Task<IResult> SampleAsync(
        string report, IReportCatalog catalog, ReportPathResolver paths, CancellationToken cancellationToken)
    {
        if (Find(catalog, report) is not { } found) return NotAReport(report);

        string? json = null, version = null;
        if (found.SampleJsonPath is { } sample)
        {
            byte[] bytes;
            try
            {
                bytes = await File.ReadAllBytesAsync(Path.Combine(paths.Root, paths.Resolve(sample, ".sample.json")), cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Deleted, renamed or locked since the catalog was read.
                return Results.Json(new StudioError("not-found", $"'{sample}' could not be read."),
                    statusCode: StatusCodes.Status404NotFound);
            }
            try
            {
                json = StudioFileService.DecodeSample(bytes);
            }
            catch (DecoderFallbackException)
            {
                // Saving would silently replace what could not be read.
                return Results.Json(new StudioError("sample", $"'{sample}' is not UTF-8 text."),
                    statusCode: StatusCodes.Status422UnprocessableEntity);
            }
            version = StudioFileService.VersionOf(bytes);
        }
        return Results.Json(new { json, path = SamplePathOf(found), version });
    }

    private static async Task<IResult> RenderAsync(
        RenderRequest request, string assetsBase, IReportCatalog catalog, IReportEngine engine,
        ReportForgeOptions options, ReportPathResolver paths, ILogger logger, bool detailed, CancellationToken cancellationToken)
    {
        if (Find(catalog, request.Report) is not { } report) return NotAReport(request.Report);

        var json = string.IsNullOrWhiteSpace(request.Json) ? "{}" : request.Json;
        try
        {
            if (request.Format == "pdf")
            {
                var pdf = await engine.RenderPdfFromJsonAsync(report.RelativePath, json,
                    new() { EnableJavaScript = request.EnableJavaScript, Tenant = request.Tenant, JsonBinding = JsonModelBinding.Lenient },
                    cancellationToken);
                return Results.File(pdf, "application/pdf");
            }

            var html = await engine.RenderHtmlFromJsonAsync(
                report.RelativePath, json,
                new RenderOptions { Tenant = request.Tenant, JsonBinding = JsonModelBinding.Lenient }, cancellationToken);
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
            // The message can carry the converter's address and what it answered; the log has it.
            return Error("pdf", detailed ? ex.Message : "The PDF could not be produced. See the server log.");
        }
        catch (Exception ex)
        {
            // Anything thrown by template code, such as a missing property on a dynamic model.
            logger.LogWarning(ex, "Preview failed for {Report}.", report.RelativePath);
            return Error("runtime", detailed ? $"{ex.GetType().Name}: {ex.Message}" : "The report failed to render. See the server log.");
        }

        static IResult Error(string type, string message, IReadOnlyList<ReportDiagnostic>? diagnostics = null) =>
            Results.Json(new StudioError(type, message, diagnostics), statusCode: StatusCodes.Status422UnprocessableEntity);
    }

    // The compiler's path is absolute and uses the machine's separators; report paths use "/" everywhere, which is
    // what the editor matches its tabs and error markers against (on Windows they were "Sales\\Order.cshtml").
    private static string? Shorten(string? file, string root) => file?
        .Replace('\\', '/')
        .Replace(root.Replace('\\', '/'), "", StringComparison.OrdinalIgnoreCase)
        .Replace(RuntimeRazorTemplateCompiler.Prefix, "")
        .TrimStart('/');

    private static async Task<IResult> SaveSampleAsync(
        SaveSampleRequest request, HttpContext http, ILoggerFactory logs, IReportCatalog catalog, StudioFileService files,
        CancellationToken cancellationToken)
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

        try
        {
            var saved = await files.SaveSampleAsync(SamplePathOf(report), request.Json, request.Version, cancellationToken);
            EditorEndpoints.LogWrite(logs, http, "saved", saved.Path);
            return Results.Json(new { path = saved.Path, version = saved.Version });
        }
        catch (StudioFileException ex) when (ex.Status == StatusCodes.Status409Conflict)
        {
            return Results.Json(new { type = "conflict", message = ex.Message, version = ex.CurrentVersion }, statusCode: ex.Status);
        }
        catch (StudioFileException ex)
        {
            return Invalid(ex.Message);
        }

        static IResult Invalid(string message) =>
            Results.Json(new StudioError("save", message), statusCode: StatusCodes.Status422UnprocessableEntity);
    }

    private static IResult Asset(
        string file, HttpContext http, IReportAssetProvider assets, string assetsBase, string? tenant)
    {
        if (assets.Find(file, tenant) is not { } asset) return Results.NotFound();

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

            // New code applied by hot reload; one pending signal is enough however many arrive.
            var applied = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
            void CodeApplied() => applied.Writer.TryWrite(true);
            StudioHotReload.Applied += CodeApplied;
            try
            {
                await using var changes = catalog.WatchAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                var next = changes.MoveNextAsync().AsTask(); // subscribes before the client is told it is connected
                var code = applied.Reader.ReadAsync(stop.Token).AsTask();
                try
                {
                    await Send(": connected\n\n");
                    while (true)
                    {
                        var first = await Task.WhenAny(next, code, Task.Delay(Heartbeat, stop.Token));
                        if (first == code)
                        {
                            await code;
                            await Send("event: code\ndata: {}\n\n");
                            code = applied.Reader.ReadAsync(stop.Token).AsTask();
                            continue;
                        }
                        if (first != next)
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
                    await code.ContinueWith(t => t.Exception, TaskScheduler.Default);
                }
            }
            catch (OperationCanceledException)
            {
                // The tab closed or the application is stopping.
            }
            finally
            {
                StudioHotReload.Applied -= CodeApplied;
            }

            async Task Send(string text)
            {
                await response.WriteAsync(text, stop.Token);
                await response.Body.FlushAsync(stop.Token);
            }
        }
    }
}
