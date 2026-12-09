using System.IO.Compression;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Preview;

internal sealed record SaveFileRequest(string Path, string Content, string? Version);

internal sealed record NewFileRequest(string Path);

/// <summary>Template editing. Writing templates means running code, so it has its own switch.</summary>
internal static class EditorEndpoints
{
    private const string ResourcePrefix = "AspNet.Core.ReportForge.Editor/";

    private static readonly Lazy<IReadOnlyDictionary<string, string>> EditorFiles = new(() =>
        typeof(EditorEndpoints).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            // Folder separators in resource names follow the machine that built the package.
            .ToDictionary(name => name[ResourcePrefix.Length..].Replace('\\', '/'), name => name, StringComparer.Ordinal));

    // Weak: the bytes differ between the compressed and the plain answer.
    private static readonly string EditorTag = $"W/\"{typeof(EditorEndpoints).Assembly.ManifestModule.ModuleVersionId:N}\"";

    /// <summary>On only when asked for and the application runs in Development.</summary>
    public static bool IsEnabled(IHostEnvironment environment, ReportForgeOptions options) =>
        options.StudioAllowEditing && environment.IsDevelopment();

    public static void Map(RouteGroupBuilder studio)
    {
        var group = studio.MapGroup("");
        group.AddEndpointFilter(async (context, next) =>
        {
            var services = context.HttpContext.RequestServices;
            var environment = (IHostEnvironment)services.GetService(typeof(IHostEnvironment))!;
            var options = (IOptions<ReportForgeOptions>)services.GetService(typeof(IOptions<ReportForgeOptions>))!;
            return IsEnabled(environment, options.Value)
                ? await next(context)
                : Results.Text("Template editing is not enabled.", statusCode: StatusCodes.Status403Forbidden);
        });

        group.MapGet("/api/files", (StudioFileService files) => Results.Json(files.List()));
        group.MapGet("/api/components", (StudioFileService files) => Results.Json(new
        {
            sources = files.ComponentSources(),
            watching = Environment.GetEnvironmentVariable("DOTNET_WATCH") == "1",
        }));
        group.MapGet("/api/file", (string path, StudioFileService files, CancellationToken ct) =>
            Run(() => files.ReadAsync(path, ct)));
        group.MapPost("/api/file", (SaveFileRequest request, StudioFileService files, HttpContext http, ILoggerFactory logs,
            CancellationToken ct) => request.Path is null || request.Content is null
                ? Task.FromResult(Results.BadRequest())
                : Run(() => files.SaveAsync(request.Path, request.Content, request.Version, ct), http, logs, "saved"));
        group.MapPost("/api/file/new", (NewFileRequest request, StudioFileService files, HttpContext http, ILoggerFactory logs,
            CancellationToken ct) => request.Path is null
                ? Task.FromResult(Results.BadRequest())
                : Run(() => files.CreateAsync(request.Path, ct), http, logs, "created"));
        group.MapGet("/editor/{**file}", Script);
    }

    /// <summary>Records who changed which file; every write the studio makes goes through here.</summary>
    internal static void LogWrite(ILoggerFactory logs, HttpContext http, string action, string path) =>
        logs.CreateLogger("AspNet.Core.ReportForge.Studio").LogInformation("Studio: {User} {Action} {Path}",
            http.User.Identity?.Name ?? "anonymous", action, path);

    private static async Task<IResult> Run(
        Func<Task<StudioFile>> action, HttpContext? http = null, ILoggerFactory? logs = null, string? verb = null)
    {
        try
        {
            var file = await action();
            if (verb is not null)
            {
                LogWrite(logs!, http!, verb, file.Path);
            }
            return Results.Json(file);
        }
        catch (StudioFileException ex)
        {
            return Results.Json(new { type = "file", message = ex.Message, version = ex.CurrentVersion }, statusCode: ex.Status);
        }
    }

    /// <summary>Serves the bundled editor, which is stored compressed.</summary>
    private static IResult Script(string file, HttpContext http)
    {
        if (!EditorFiles.Value.TryGetValue(file + ".gz", out var resource)) return Results.NotFound();

        // The files change only with the package, so the editor is revalidated with the package's identity instead of
        // being kept for a fixed time: an upgrade must not leave the browser running the old editor.
        http.Response.Headers.ETag = EditorTag;
        http.Response.Headers.CacheControl = "private, no-cache";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.Vary = "Accept-Encoding";
        if (http.Request.Headers.IfNoneMatch.Contains(EditorTag)) return Results.StatusCode(StatusCodes.Status304NotModified);

        var stream = typeof(EditorEndpoints).Assembly.GetManifestResourceStream(resource)!;
        var contentType = Path.GetExtension(file) switch
        {
            ".js" => "text/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".ttf" => "font/ttf",
            _ => "application/octet-stream",
        };

        if (http.Request.Headers.AcceptEncoding.ToString().Contains("gzip", StringComparison.OrdinalIgnoreCase))
        {
            http.Response.Headers.ContentEncoding = "gzip";
            return Results.Stream(stream, contentType);
        }
        return Results.Stream(new GZipStream(stream, CompressionMode.Decompress), contentType);
    }
}
