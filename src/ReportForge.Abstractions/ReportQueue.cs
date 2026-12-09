namespace AspNet.Core.ReportForge;

/// <summary>Where a background report is.</summary>
public enum ReportJobState
{
    /// <summary>Waiting for a worker.</summary>
    Queued,

    /// <summary>Being rendered.</summary>
    Running,

    /// <summary>The PDF is ready.</summary>
    Completed,

    /// <summary>It could not be produced; see <see cref="ReportJob.Error"/>.</summary>
    Failed,
}

/// <summary>A report to produce in the background.</summary>
/// <param name="ReportPath">Path relative to the reports directory.</param>
public sealed record ReportJobSubmission(string ReportPath)
{
    /// <summary>
    /// The .NET object used as the model. It is read later, on another thread: pass finished data, not entities
    /// that load lazily or objects you will go on changing.
    /// </summary>
    public object? Model { get; init; }

    /// <summary>A JSON document used as the model instead of <see cref="Model"/>.</summary>
    public string? Json { get; init; }

    /// <summary>Page settings, tenant and watermark.</summary>
    public PdfRenderOptions? Options { get; init; }

    /// <summary>
    /// Who the job belongs to. The HTTP endpoints set it from the signed-in user and show a job to nobody else.
    /// Jobs without an owner are not visible over HTTP.
    /// </summary>
    public string? Owner { get; init; }
}

/// <summary>The state of a background report.</summary>
/// <param name="Id">Unguessable identifier.</param>
/// <param name="ReportPath">The report.</param>
/// <param name="Owner">See <see cref="ReportJobSubmission.Owner"/>.</param>
/// <param name="State">Where it is.</param>
/// <param name="CreatedAt">When it was queued.</param>
public sealed record ReportJob(string Id, string ReportPath, string? Owner, ReportJobState State, DateTimeOffset CreatedAt)
{
    /// <summary>When it completed or failed.</summary>
    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>Size of the PDF in bytes.</summary>
    public long? Size { get; init; }

    /// <summary>Why it failed. May name internal details: do not show it to untrusted users.</summary>
    public string? Error { get; init; }

    /// <summary>Completed or failed.</summary>
    public bool IsFinished => State is ReportJobState.Completed or ReportJobState.Failed;
}

/// <summary>
/// Produces reports in the background. The queue lives in this process: jobs that have not finished are lost when
/// it stops, and other instances of the application do not see them. It is meant for a single instance; see
/// <see cref="IReportJobStore"/> for what that means for a shared job store.
/// </summary>
public interface IReportQueue
{
    /// <summary>Queues a report.</summary>
    /// <exception cref="ReportQueueFullException">A limit is reached; try again later.</exception>
    Task<ReportJob> EnqueueAsync(ReportJobSubmission submission, CancellationToken cancellationToken = default);

    /// <summary>The job, or null if there is none or it has expired.</summary>
    Task<ReportJob?> FindAsync(string jobId, CancellationToken cancellationToken = default);

    /// <summary>The job now and after each change, ending when it has finished or no longer exists.</summary>
    IAsyncEnumerable<ReportJob> WatchAsync(string jobId, CancellationToken cancellationToken = default);

    /// <summary>The PDF of a completed job, or null. The caller closes the stream.</summary>
    Task<Stream?> OpenResultAsync(string jobId, CancellationToken cancellationToken = default);

    /// <summary>Removes a finished job and its PDF. False if there is no such job or it has not finished.</summary>
    Task<bool> DeleteAsync(string jobId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Keeps job records. The built-in store is in memory. A persistent one keeps history across restarts, where
/// unfinished jobs are then reported as failed; it does not make them run again.
/// </summary>
/// <remarks>
/// The queue is for a single instance of the application. On start-up it fails every unfinished job in the store
/// that was created before it started, taking them for jobs of an earlier run, so a store shared by several running
/// instances (or by a rolling deployment's old and new instance) would have one instance fail the running jobs of
/// another. Give each instance its own store, or one that is scoped to the instance.
/// </remarks>
public interface IReportJobStore
{
    /// <summary>Adds or replaces a record.</summary>
    Task SaveAsync(ReportJob job, CancellationToken cancellationToken = default);

    /// <summary>The record, or null.</summary>
    Task<ReportJob?> FindAsync(string jobId, CancellationToken cancellationToken = default);

    /// <summary>All records.</summary>
    Task<IReadOnlyList<ReportJob>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Removes a record if present.</summary>
    Task RemoveAsync(string jobId, CancellationToken cancellationToken = default);
}

/// <summary>Keeps finished PDFs, for example on disk or in cloud storage. Names are letters and digits only.</summary>
public interface IReportBlobStore
{
    /// <summary>
    /// Stores what <paramref name="write"/> produces and returns its length. Nothing is stored if it fails.
    /// </summary>
    Task<long> WriteAsync(string name, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken = default);

    /// <summary>The content, or null if there is none.</summary>
    Task<Stream?> OpenReadAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Removes content if present.</summary>
    Task DeleteAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Removes content written before <paramref name="olderThan"/>, including what a stopped process left.</summary>
    Task DeleteExpiredAsync(DateTimeOffset olderThan, CancellationToken cancellationToken = default);
}

/// <summary>Settings for background reports.</summary>
public sealed class ReportQueueOptions
{
    /// <summary>Jobs that may wait; their models are held in memory.</summary>
    public int Capacity { get; set; } = 100;

    /// <summary>
    /// Reports produced at the same time. Default: half of <see cref="ReportForgeOptions.MaxConcurrentPdfRenders"/>
    /// (at least one), so that background work leaves room for direct requests.
    /// </summary>
    public int? Workers { get; set; }

    /// <summary>Unfinished jobs one owner may have.</summary>
    public int MaxPendingJobsPerOwner { get; set; } = 5;

    /// <summary>Jobs, finished ones included, kept for one owner.</summary>
    public int MaxStoredJobsPerOwner { get; set; } = 50;

    /// <summary>How long a finished job and its PDF are kept.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Print time allowed for a job that does not set <see cref="PdfRenderOptions.Timeout"/>.</summary>
    public TimeSpan PdfTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Folder for the built-in PDF store, relative to the content root. It holds report data: keep it out of
    /// web-served folders and source control. Default <c>App_Data/report-jobs</c>.
    /// </summary>
    public string ResultsDirectory { get; set; } = Path.Combine("App_Data", "report-jobs");

    /// <summary>Largest model, in characters of JSON, that the HTTP endpoint accepts. Must be positive.</summary>
    public int MaxRequestModelLength { get; set; } = 1024 * 1024;
}
