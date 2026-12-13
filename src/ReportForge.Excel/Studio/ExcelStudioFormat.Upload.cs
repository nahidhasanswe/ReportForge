using AspNet.Core.ReportForge.Preview;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Excel;

// Uploading a template: replace the Excel report that is open, or add a new one. A write to the reports directory, so it is as
// restricted as the text editor, and the file is checked like any template before it reaches the disk.
internal sealed partial class ExcelStudioFormat
{
    private static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04];

    private async Task<IResult> UploadAsync(HttpContext http, StudioFileService files, IOptions<ReportForgeOptions> options, ILoggerFactory loggers)
    {
        if (!EditorEndpoints.IsEnabled(environment, options.Value))
            return Results.Text("Template editing is not enabled.", statusCode: StatusCodes.Status403Forbidden);

        var path = http.Request.Query["path"].ToString();
        var version = http.Request.Query["version"].ToString();
        var replacing = version.Length > 0;
        if (path.Length == 0) return Failure("file", "Say where the workbook goes: a path ending in .xlsx.", StatusCodes.Status422UnprocessableEntity);
        // Replacing is for an Excel report that is listed; adding must not be a way to overwrite anything else.
        if (replacing && Find(http, path) is null) return NotAReport(path);

        var ct = http.RequestAborted;
        try
        {
            ExcelTemplateEditor.CheckPlace(path);
            var bytes = await ReadBodyAsync(http, engine.Limits.MaxTemplateBytes, ct);
            PreparedTemplate? prepared = null;
            var saved = await files.SaveTemplateAsync(path, bytes, replacing ? version : null,
                async (content, token) => prepared = await ValidateAsync(path, content, token), ct);

            EditorEndpoints.LogWrite(loggers, http, replacing ? "replaced" : "uploaded", saved.Path);
            var plan = prepared!.Plan;
            return Results.Json(new
            {
                path = saved.Path, version = saved.Version, format = "excel",
                placeholders = plan.Placeholders.Count, regions = plan.RegionCount, replaced = replacing,
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Results.Empty;
        }
        catch (UploadTooLargeException tooLarge)
        {
            return Failure("limit", $"The workbook is larger than the {tooLarge.Limit:N0} bytes allowed for a template.", StatusCodes.Status413PayloadTooLarge);
        }
        catch (StudioFileException refused)
        {
            return Results.Json(new { type = "file", message = refused.Message, version = refused.CurrentVersion }, statusCode: refused.Status);
        }
        catch (Exception e)
        {
            return Describe(e, new ReportDescriptor(path, path, null, null) { Format = ReportFormat.Excel });
        }
    }

    // The template file itself, not a render of it: what "Download current" gives before a replace. Editing only, like the upload.
    private IResult Template(HttpContext http, IOptions<ReportForgeOptions> options, string? report, string? tenant)
    {
        if (!EditorEndpoints.IsEnabled(environment, options.Value))
            return Results.Text("Template editing is not enabled.", statusCode: StatusCodes.Status403Forbidden);
        if (Find(http, report) is not { } found) return NotAReport(report);
        try
        {
            var bytes = engine.Templates.ReadRaw(found.RelativePath, tenant);
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(bytes, ReportFormats.ExcelContentType, SafeFileName(Path.GetFileNameWithoutExtension(found.RelativePath)) + ".xlsx");
        }
        catch (Exception e)
        {
            return Describe(e, found);
        }
    }

    private Task<IResult> TemplateAsync(HttpContext http, IOptions<ReportForgeOptions> options, string? report, string? tenant) =>
        Task.FromResult(Template(http, options, report, tenant));

    // The version of the report's file, or null when it cannot be read.
    private string? VersionOnDisk(ReportDescriptor report, string? tenant)
    {
        try { return StudioFileService.VersionOf(engine.Templates.ReadRaw(report.RelativePath, tenant)); }
        catch (Exception e) when (e is ReportException or IOException or UnauthorizedAccessException) { return null; }
    }

    // Looks at the file as the engine would before it opens it, and reads its placeholders: nothing is saved that could not be rendered.
    private async Task<PreparedTemplate> ValidateAsync(string path, byte[] content, CancellationToken ct)
    {
        if (content.Length < ZipSignature.Length || !content.AsSpan(0, ZipSignature.Length).SequenceEqual(ZipSignature))
            throw new ReportTemplateException(TemplatePackageInspector.NotAZipReason(content));
        return await engine.RunAsync("upload", null, _ => engine.Templates.Prepare(path, content), ct);
    }

    private static async Task<byte[]> ReadBodyAsync(HttpContext http, long limit, CancellationToken ct)
    {
        if (http.Request.ContentLength > limit) throw new UploadTooLargeException(limit);
        var feature = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = limit;

        // Counted as it arrives: the length the client states is not trusted.
        using var buffer = new MemoryStream();
        var chunk = new byte[81_920];
        try
        {
            int read;
            while ((read = await http.Request.Body.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > limit) throw new UploadTooLargeException(limit);
                buffer.Write(chunk, 0, read);
            }
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            throw new UploadTooLargeException(limit);
        }
        return buffer.ToArray();
    }

    private sealed class UploadTooLargeException(long limit) : Exception
    {
        public long Limit { get; } = limit;
    }
}
