using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AspNet.Core.ReportForge.Preview;

internal sealed record RunProcedureRequest(string Report, string? Parameters);

/// <summary><b>Run SP</b>: present only with a handler that allows it, and only in Development.</summary>
internal static class ProcedureEndpoints
{
    private const int MaxResultCharacters = 1024 * 1024;

    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/api/sp", DescribeAsync);
        group.MapPost("/api/sp/run", RunAsync);
    }

    private static ISpPreviewHandler? Handler(HttpContext http) =>
        http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment()
            && http.RequestServices.GetService<ISpPreviewHandler>() is { Enabled: true } handler
            ? handler
            : null;

    private static async Task<IResult> DescribeAsync(string report, HttpContext http, IReportCatalog catalog)
    {
        if (Handler(http) is not { } handler || catalog.GetReports().All(r => r.RelativePath != report))
            return Results.Json(new { available = false });
        try
        {
            return await handler.DescribeAsync(report, http.RequestAborted) is { } sp
                ? Results.Json(new { available = true, procedure = sp.Procedure, parameters = sp.ParametersJson })
                : Results.Json(new { available = false });
        }
        catch (Exception ex)
        {
            return Failed(ex.Message);
        }
    }

    private static async Task<IResult> RunAsync(
        RunProcedureRequest request, HttpContext http, IReportCatalog catalog, ILoggerFactory logs)
    {
        if (Handler(http) is not { } handler)
            return Results.Text("Running procedures is not enabled.", statusCode: StatusCodes.Status403Forbidden);
        if (catalog.GetReports().All(r => r.RelativePath != request.Report))
            return Results.NotFound();

        var logger = logs.CreateLogger("AspNet.Core.ReportForge.Studio");
        logger.LogInformation("{User} ran the procedure of {Report} from the studio",
            http.User.Identity?.Name ?? "anonymous", request.Report);
        try
        {
            var json = await handler.RunAsync(request.Report, request.Parameters, http.RequestAborted);
            return json.Length <= MaxResultCharacters
                ? Results.Json(new { json })
                : Failed("The result is larger than 1 MB. Use parameters that return less.");
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            return Results.Empty;
        }
        catch (Exception ex)
        {
            // Development only, so the database's own message is shown.
            logger.LogWarning(ex, "Run SP failed for {Report}.", request.Report);
            return Failed(ex.Message);
        }
    }

    private static IResult Failed(string message) =>
        Results.Json(new StudioError("procedure", message), statusCode: StatusCodes.Status422UnprocessableEntity);
}
