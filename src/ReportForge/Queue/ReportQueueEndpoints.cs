using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using AspNet.Core.ReportForge;
using AspNet.Core.ReportForge.Discovery;
using AspNet.Core.ReportForge.Queue;

namespace AspNet.Core.ReportForge
{
    /// <summary>What a client asks the queue to produce.</summary>
    /// <param name="Report">A report from the catalog.</param>
    /// <param name="Model">Its data as JSON.</param>
    public sealed record ReportEnqueueRequest(string Report, JsonElement? Model = null);

    /// <summary>A job as the endpoints show it.</summary>
    /// <param name="Id">Identifier.</param>
    /// <param name="Report">The report.</param>
    /// <param name="Status"><c>queued</c>, <c>running</c>, <c>completed</c> or <c>failed</c>.</param>
    /// <param name="CreatedAt">When it was queued.</param>
    /// <param name="FinishedAt">When it ended.</param>
    /// <param name="Size">PDF size in bytes.</param>
    public sealed record ReportJobStatus(
        string Id, string Report, string Status, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt, long? Size)
    {
        /// <summary><c>pdf</c> or <c>excel</c>.</summary>
        public string Format { get; init; } = "pdf";
    }

    /// <summary>
    /// Decides whether the signed-in user may queue this report with this data. Return the settings to render it
    /// with (including the user's tenant, which the client cannot choose), or null to refuse.
    /// </summary>
    public delegate ValueTask<PdfRenderOptions?> ReportEnqueueAuthorizer(HttpContext context, ReportEnqueueRequest request);
}

namespace Microsoft.AspNetCore.Builder
{
    /// <summary>HTTP access to background reports.</summary>
    public static class ReportQueueEndpointRouteBuilderExtensions
    {
        /// <summary>
        /// Maps <c>POST enqueue</c>, <c>GET jobs/{id}</c>, <c>GET jobs/{id}/events</c> (server-sent events),
        /// <c>GET jobs/{id}/download</c> and <c>DELETE jobs/{id}</c>. All require a signed-in user; a job is visible
        /// only to the user who queued it. Configure authentication and authorization in the application, and add
        /// rate limiting where users are not trusted. With cookie sign-in, do not allow other sites through CORS.
        /// </summary>
        /// <param name="endpoints">The application.</param>
        /// <param name="prefix">Where to map, for example <c>/api/reports</c>.</param>
        /// <param name="authorize">Required: see <see cref="ReportEnqueueAuthorizer"/>.</param>
        public static RouteGroupBuilder MapReportQueueEndpoints(
            this IEndpointRouteBuilder endpoints, string prefix, ReportEnqueueAuthorizer authorize)
        {
            ArgumentNullException.ThrowIfNull(endpoints);
            ArgumentNullException.ThrowIfNull(authorize);
            if (endpoints.ServiceProvider.GetService<IReportQueue>() is null)
                throw new InvalidOperationException("Call AddReportForge(...).AddBackgroundReportQueue() first.");

            var group = endpoints.MapGroup(prefix).RequireAuthorization();
            ReportQueueEndpoints.Map(group, authorize,
                endpoints.ServiceProvider.GetRequiredService<IOptions<ReportQueueOptions>>().Value);
            return group;
        }
    }
}

namespace AspNet.Core.ReportForge.Queue
{
    internal static class ReportQueueEndpoints
    {
        public static void Map(RouteGroupBuilder group, ReportEnqueueAuthorizer authorize, ReportQueueOptions options)
        {
            // Room for the envelope around the model, and for characters of several bytes.
            var sizeLimit = new RequestSizeLimitAttribute(options.MaxRequestModelLength * 4L + 4096);
            group.MapPost("/enqueue", (ReportEnqueueRequest request, HttpContext http, IReportQueue queue,
                    IReportCatalog catalog, IReportUserAccessor userAccessor) => EnqueueAsync(request, http, queue, catalog, authorize, options, userAccessor))
                .WithMetadata(sizeLimit);

            group.MapGet("/jobs/{id}", async (string id, HttpContext http, IReportQueue queue, IReportUserAccessor userAccessor) =>
            {
                NoStore(http);
                return await OwnAsync(id, http, queue, userAccessor) is { } job ? Results.Json(Status(job)) : Results.NotFound();
            });

            group.MapGet("/jobs/{id}/events", async (string id, HttpContext http, IReportQueue queue,
                IHostApplicationLifetime lifetime, IReportUserAccessor userAccessor) =>
            {
                if (await OwnAsync(id, http, queue, userAccessor) is null) return Results.NotFound();
                NoStore(http);
                return TypedResults.ServerSentEvents(Events(id, queue, lifetime.ApplicationStopping, http.RequestAborted));
            });

            group.MapGet("/jobs/{id}/download", async (string id, HttpContext http, IReportQueue queue, IReportUserAccessor userAccessor) =>
            {
                if (await OwnAsync(id, http, queue, userAccessor) is not { } job) return Results.NotFound();
                if (job.State != ReportJobState.Completed) return Results.Text("The report is not ready.", statusCode: 409);
                if (await queue.OpenResultAsync(job.Id, http.RequestAborted) is not { } result) return Results.NotFound();
                NoStore(http);
                return Results.File(result, ReportFormats.ContentTypeOf(job.Format),
                    Path.GetFileNameWithoutExtension(job.ReportPath) + ReportFormats.ExtensionOf(job.Format));
            });

            group.MapDelete("/jobs/{id}", async (string id, HttpContext http, IReportQueue queue, IReportUserAccessor userAccessor) =>
            {
                if (await OwnAsync(id, http, queue, userAccessor) is not { } job) return Results.NotFound();
                return await queue.DeleteAsync(job.Id, http.RequestAborted)
                    ? Results.NoContent()
                    : Results.Text("The report has not finished.", statusCode: 409);
            });
        }

        private static async Task<IResult> EnqueueAsync(ReportEnqueueRequest request, HttpContext http, IReportQueue queue,
            IReportCatalog catalog, ReportEnqueueAuthorizer authorize, ReportQueueOptions options, IReportUserAccessor userAccessor)
        {
            if (userAccessor.UserId is not { } owner) return Results.StatusCode(StatusCodes.Status403Forbidden);

            var json = request.Model is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } model
                ? model.GetRawText()
                : null;
            if (json?.Length > options.MaxRequestModelLength)
                return Results.Text("The report data is too large.", statusCode: StatusCodes.Status413PayloadTooLarge);

            // Only what the catalog lists: no layouts, partials or other paths.
            // The built-in catalog answers without scanning the directory, which would cost every request a full read.
            var known = catalog is FileSystemReportCatalog files
                ? files.Contains(request.Report)
                : catalog.GetReports().Any(r => r.RelativePath == request.Report);
            // Authorize first, so a user who may not render cannot tell a report that exists from one that does not.
            var renderOptions = await authorize(http, request);
            if (renderOptions is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!known) return Results.NotFound();

            try
            {
                var job = await queue.EnqueueAsync(
                    new ReportJobSubmission(request.Report)
                    {
                        Json = json, Options = renderOptions, Owner = owner,
                        Format = request.Report.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ? ReportFormat.Excel : ReportFormat.Pdf,
                    },
                    http.RequestAborted);
                var path = http.Request.Path.Value!.TrimEnd('/');
                var location = $"{http.Request.PathBase}{path[..path.LastIndexOf('/')]}/jobs/{job.Id}";
                return Results.Accepted(location, new { jobId = job.Id });
            }
            catch (ReportQueueFullException ex)
            {
                http.Response.Headers.RetryAfter = "30";
                return Results.Text(ex.Message, statusCode: StatusCodes.Status429TooManyRequests);
            }
        }

        // Somebody else's job looks exactly like one that does not exist.
        private static async Task<ReportJob?> OwnAsync(string id, HttpContext http, IReportQueue queue, IReportUserAccessor userAccessor) =>
            userAccessor.UserId is { } owner && await queue.FindAsync(id, http.RequestAborted) is { } job && job.Owner == owner
                ? job
                : null;

        // The failure reason stays in the log: it can name files, tables or servers.
        private static ReportJobStatus Status(ReportJob job) => new(
            job.Id, job.ReportPath, job.State.ToString().ToLowerInvariant(), job.CreatedAt, job.FinishedAt, job.Size)
            { Format = job.Format.ToString().ToLowerInvariant() };

        private static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "no-store";

        private static async IAsyncEnumerable<SseItem<ReportJobStatus>> Events(string id, IReportQueue queue,
            CancellationToken stopping, [EnumeratorCancellation] CancellationToken aborted = default)
        {
            using var ending = CancellationTokenSource.CreateLinkedTokenSource(stopping, aborted);
            await using var changes = queue.WatchAsync(id, ending.Token).GetAsyncEnumerator(ending.Token);
            while (true)
            {
                try
                {
                    if (!await changes.MoveNextAsync()) yield break;
                }
                catch (OperationCanceledException)
                {
                    yield break;
                }
                yield return new SseItem<ReportJobStatus>(Status(changes.Current), "status");
            }
        }
    }
}
