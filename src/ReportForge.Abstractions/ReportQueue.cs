namespace AspNet.Core.ReportForge;

/// <summary>Where a background report is.</summary>
public enum ReportJobState
{
    /// <summary>Waiting for a worker.</summary>
    Queued,

    /// <summary>Being rendered.</summary>
    Running,

    /// <summary>The document (PDF or workbook) is ready.</summary>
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

    /// <summary>
    /// <see cref="ReportFormat.Pdf"/> for a Razor report, <see cref="ReportFormat.Excel"/> for an <c>.xlsx</c> template (which needs
    /// the Excel package). <see cref="ReportFormat.Html"/> is not a job. Page settings in <see cref="Options"/> apply to PDF only;
    /// the tenant and JSON binding apply to both.
    /// </summary>
    public ReportFormat Format { get; init; } = ReportFormat.Pdf;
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

    /// <summary>The kind of document: <see cref="ReportFormat.Pdf"/> (the default) or <see cref="ReportFormat.Excel"/>.</summary>
    public ReportFormat Format { get; init; } = ReportFormat.Pdf;

    /// <summary>Completed or failed.</summary>
    public bool IsFinished => State is ReportJobState.Completed or ReportJobState.Failed;
}

/// <summary>
/// Produces reports in the background. By default the queue lives in this process: jobs that have not finished are
/// lost when it stops, and other instances of the application do not see them. With <see cref="ReportQueueOptions.Durable"/>
/// and a durable store, jobs are kept in the store and run again after a restart or crash. It is meant for a single instance; see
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
/// Keeps job records. The built-in store is in memory; <c>AddReportForgeEfCoreJobStore</c> (EntityFrameworkCore package) keeps them in a database. A persistent one keeps history across restarts, where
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

/// <summary>What a worker needs to produce a report that was queued earlier, possibly by another process.</summary>
/// <param name="Json">The model as JSON, or null for a report without one.</param>
/// <param name="OptionsJson">The <see cref="PdfRenderOptions"/> as JSON, or null for the defaults.</param>
public sealed record ReportJobPayload(string? Json, string? OptionsJson);

/// <summary>A job taken from the store by one worker, which has it on loan until its lease passes.</summary>
/// <param name="Job">The record, now running.</param>
/// <param name="Payload">What to render.</param>
/// <param name="Attempts">How many times it has been taken, this one included.</param>
public sealed record ClaimedReportJob(ReportJob Job, ReportJobPayload Payload, int Attempts);

/// <summary>
/// A store that is also the queue: jobs and what is needed to run them are kept together, workers take them from
/// it, and a job whose worker disappeared is given to another. This is what lets a job outlive the process that
/// accepted it. A worker owns a job only while its lease lasts: every change after <see cref="ClaimNextAsync"/>
/// names the worker and is ignored (returns false) if the lease has passed to someone else. Times are taken from
/// the database, not from the callers' clocks.
/// </summary>
public interface IDurableReportJobStore : IReportJobStore
{
    /// <summary>Records a queued job together with its payload, or neither.</summary>
    Task EnqueueAsync(ReportJob job, ReportJobPayload payload, CancellationToken cancellationToken = default);

    /// <summary>How many jobs wait for a worker.</summary>
    Task<int> CountQueuedAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes the oldest waiting job: it becomes running and is leased to <paramref name="workerId"/>. Null if none waits.
    /// </summary>
    Task<ClaimedReportJob?> ClaimNextAsync(string workerId, TimeSpan lease, CancellationToken cancellationToken = default);

    /// <summary>Extends the lease. False if the worker no longer holds it.</summary>
    Task<bool> RenewLeaseAsync(string jobId, string workerId, TimeSpan lease, CancellationToken cancellationToken = default);

    /// <summary>Records the PDF and drops the payload. False if the worker no longer holds the lease.</summary>
    Task<bool> CompleteAsync(string jobId, string workerId, long size, CancellationToken cancellationToken = default);

    /// <summary>Records the failure and drops the payload. False if the worker no longer holds the lease.</summary>
    Task<bool> FailAsync(string jobId, string workerId, string error, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives the job back, without counting the attempt, for example because the application is stopping.
    /// False if the worker no longer holds the lease.
    /// </summary>
    Task<bool> ReleaseAsync(string jobId, string workerId, CancellationToken cancellationToken = default);

    /// <summary>The running jobs whose lease has run out: their worker is gone or no longer keeping up.</summary>
    Task<IReadOnlyList<string>> ListExpiredAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Completes a job whose lease has run out, because its PDF turned out to be stored after all: the worker
    /// stopped between storing it and saying so. False if the job is no longer in that state.
    /// </summary>
    Task<bool> CompleteExpiredAsync(string jobId, long size, CancellationToken cancellationToken = default);

    /// <summary>
    /// Of <paramref name="jobIds"/>, returns to the queue those that are still running with a lease that has run out,
    /// or fails them once they have been taken <paramref name="maxAttempts"/> times. Only the jobs named are touched:
    /// the caller has looked at each of them first (see <see cref="ListExpiredAsync"/>). Returns the jobs it changed.
    /// </summary>
    Task<IReadOnlyList<string>> RequeueExpiredAsync(
        IReadOnlyCollection<string> jobIds, int maxAttempts, CancellationToken cancellationToken = default);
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

    /// <summary>
    /// The length of the stored content, or null if there is none. Content is stored whole or not at all, so what is
    /// there is complete. The default opens it; override it where that is costly.
    /// </summary>
    async Task<long?> GetLengthAsync(string name, CancellationToken cancellationToken = default)
    {
        await using var content = await OpenReadAsync(name, cancellationToken);
        return content?.Length;
    }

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

    /// <summary>Time allowed for an Excel job. It is not taken from <see cref="PdfTimeout"/>: building a workbook is not printing a page.</summary>
    public TimeSpan ExcelTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Folder for the built-in PDF store, relative to the content root. It holds report data: keep it out of
    /// web-served folders and source control. Default <c>App_Data/report-jobs</c>.
    /// </summary>
    public string ResultsDirectory { get; set; } = Path.Combine("App_Data", "report-jobs");

    /// <summary>Largest model, in characters of JSON, that the HTTP endpoint accepts. Must be positive.</summary>
    public int MaxRequestModelLength { get; set; } = 1024 * 1024;

    /// <summary>
    /// Keep jobs in the job store, which must be an <see cref="IDurableReportJobStore"/>, so that a job survives
    /// the application stopping or crashing. A model passed as an object is then stored as JSON and rendered from
    /// that. The application will not start if the store is not durable.
    /// </summary>
    public bool Durable { get; set; }

    /// <summary>
    /// Durable only: how long a worker may hold a job without renewing it. After a crash the job is given to
    /// another worker once this has passed.
    /// </summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Durable only: how often idle workers look for jobs that other processes queued or abandoned.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Durable only: how many times a job is taken before it is declared failed, so that one which crashes its worker stops.</summary>
    public int MaxAttempts { get; set; } = 5;
}
