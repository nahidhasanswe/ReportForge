using Microsoft.EntityFrameworkCore;
using AspNet.Core.ReportForge;
using AspNet.Core.ReportForge.Data;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Adds the background job table to a <see cref="DbContext"/>.</summary>
public static class ReportForgeJobModelBuilderExtensions
{
    /// <summary>
    /// Maps the table that <c>AddReportForgeEfCoreJobStore</c> reads and writes. Call it from
    /// <c>OnModelCreating</c>, then add a migration: the library does not create the table itself.
    /// </summary>
    /// <param name="modelBuilder">The context's model.</param>
    /// <param name="schema">The schema, or null for the provider's default.</param>
    /// <param name="table">The table of jobs.</param>
    /// <param name="payloadTable">The table of what unfinished durable jobs need in order to run.</param>
    public static ModelBuilder ApplyReportForgeJobs(
        this ModelBuilder modelBuilder, string? schema = null, string table = "ReportJobs",
        string payloadTable = "ReportJobPayloads")
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadTable);

        modelBuilder.Entity<ReportJobRecord>(job =>
        {
            job.ToTable(table, schema);
            job.HasKey(j => j.Id);
            job.Property(j => j.Id).HasMaxLength(ReportJobRecord.MaxIdLength).IsUnicode(false).IsFixedLength().ValueGeneratedNever();
            job.Property(j => j.ReportPath).HasMaxLength(ReportJobRecord.MaxReportPathLength).IsRequired();
            job.Property(j => j.Owner).HasMaxLength(ReportJobRecord.MaxOwnerLength);
            job.Property(j => j.State).HasConversion<int>();
            // Added after the first release: a migration gives existing rows PDF.
            job.Property(j => j.Format).HasConversion<int>().HasDefaultValue(ReportFormat.Pdf);
            job.Property(j => j.Error).HasMaxLength(ReportJobRecord.MaxErrorLength);
            // The per-owner limits on admission, and the removal of expired jobs.
            job.HasIndex(j => new { j.Owner, j.State });
            job.HasIndex(j => j.FinishedAt);
            // Durable jobs: taking the oldest waiting job, and finding leases that have run out.
            job.Property(j => j.LeaseOwner).HasMaxLength(ReportJobRecord.MaxLeaseOwnerLength);
            job.HasIndex(j => new { j.State, j.CreatedAt });
            job.HasIndex(j => new { j.State, j.LeaseExpiresAt });
        });
        modelBuilder.Entity<ReportJobPayloadRecord>(payload =>
        {
            payload.ToTable(payloadTable, schema);
            payload.HasKey(p => p.JobId);
            payload.Property(p => p.JobId).HasMaxLength(ReportJobRecord.MaxIdLength).IsUnicode(false).IsFixedLength().ValueGeneratedNever();
            // Removed with the job, so that no report data outlives its job.
            payload.HasOne<ReportJobRecord>().WithOne().HasForeignKey<ReportJobPayloadRecord>(p => p.JobId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        return modelBuilder;
    }
}
