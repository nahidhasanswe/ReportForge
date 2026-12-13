namespace AspNet.Core.ReportForge.Data;

/// <summary>A background report job as stored in the database.</summary>
internal sealed class ReportJobRecord
{
    public const int MaxIdLength = 32;
    public const int MaxReportPathLength = 500;
    public const int MaxOwnerLength = 256;
    public const int MaxErrorLength = 2000;
    public const int MaxLeaseOwnerLength = 64;

    public string Id { get; set; } = "";
    public string ReportPath { get; set; } = "";
    public string? Owner { get; set; }
    public ReportJobState State { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public long? Size { get; set; }

    /// <summary>The kind of document. Rows from before the column existed read as PDF.</summary>
    public ReportFormat Format { get; set; } = ReportFormat.Pdf;
    public string? Error { get; set; }

    /// <summary>Durable jobs: how many times a worker has taken the job.</summary>
    public int Attempts { get; set; }

    /// <summary>Durable jobs: the worker that holds the job, while it does.</summary>
    public string? LeaseOwner { get; set; }

    /// <summary>Durable jobs: when the worker's hold ends unless it renews it. The database's clock.</summary>
    public DateTimeOffset? LeaseExpiresAt { get; set; }

    public static ReportJobRecord From(ReportJob job) => new()
    {
        Id = job.Id,
        ReportPath = job.ReportPath,
        Owner = job.Owner,
        State = job.State,
        CreatedAt = job.CreatedAt,
        FinishedAt = job.FinishedAt,
        Size = job.Size,
        Format = job.Format,
        Error = Truncate(job.Error),
    };

    public ReportJob ToJob() => new(Id, ReportPath, Owner, State, CreatedAt)
    {
        FinishedAt = FinishedAt,
        Size = Size,
        Format = Format,
        Error = Error,
    };

    /// <summary>The column is finite: a long message must not make the record unsavable.</summary>
    public static string? Truncate(string? error) =>
        error is { Length: > MaxErrorLength } ? error[..(MaxErrorLength - 1)] + "…" : error;
}

/// <summary>What a durable job needs in order to run, kept apart so that listing jobs never reads it.</summary>
internal sealed class ReportJobPayloadRecord
{
    /// <summary>Bumped if the layout of the stored data changes, so that old rows can still be read or refused.</summary>
    public const int CurrentVersion = 1;

    public string JobId { get; set; } = "";
    public int Version { get; set; } = CurrentVersion;
    public string? Json { get; set; }
    public string? OptionsJson { get; set; }
}
