# Plan: EF Core–backed job store for the background report queue


## Context
The background queue (`AddBackgroundReportQueue`) keeps job records in `InMemoryReportJobStore`, so job history,
status and download links vanish on restart. The seam already exists: `IReportJobStore` (Save/Find/List/Remove) in
`src/ReportForge.Abstractions/ReportQueue.cs`, registered with `TryAddSingleton` in
`src/ReportForge/Configuration/ReportQueueExtensions.cs`, so a store registered earlier wins. The goal is an EF Core
implementation of that interface, shipped in `ReportForge.EntityFrameworkCore`, which already depends on
`Microsoft.EntityFrameworkCore.Relational` and `ReportForge`.

**Scope (updated):** two phases. **Phase 1** persists job *records* (sections "Design" to "Tests" below). On its own it
still loses unfinished jobs on restart (marked Failed). **Phase 2 (section "Durable jobs")** is required to meet the
requirement that **no job is lost when the service stops**: persist the submission payload and make the DB the
queue, so unfinished jobs are re-run after restart. PDFs stay in `IReportBlobStore`; with durable jobs the blob
store must be storage that survives restarts and is shared if there are several instances (the default file store
under `App_Data` is fine for one instance). Phase 1 ships first, since Phase 2 builds on its table and store.

## Design
1. **Entity** `ReportJobRecord` (internal, in `src/ReportForge.EntityFrameworkCore/Queue/`), mapped to table
   `ReportJobs` (schema configurable):
   - `Id` char(32) PK; `ReportPath` nvarchar(500); `Owner` nvarchar(256) null; `State` int (or string);
     `CreatedAt` / `FinishedAt` datetimeoffset; `Size` bigint null; `Error` nvarchar(2000) null (truncate on save).
   - Indexes: `(Owner, State)` for the per-owner admission check; `(FinishedAt)` for expiry.
   - Map to and from the `ReportJob` record in one place (`ToRecord` / `ToJob`).
2. **Store** `EfReportJobStore<TContext>` implements `IReportJobStore`. It is a singleton because `ReportQueue`
   and the worker are singletons, so it must not hold a `DbContext`. It takes `IServiceScopeFactory` and creates a
   scope per call, which works with a plain `AddDbContext` (no `AddDbContextFactory` required).
   - `SaveAsync`: upsert. `ExecuteUpdateAsync` by Id first; if 0 rows, `Add` + `SaveChanges`; on a unique-key
     race, retry the update. No tracking, `AsNoTracking` on reads.
   - `FindAsync`: by key. `ListAsync`: all rows, ordered by `CreatedAt`. `RemoveAsync`: `ExecuteDeleteAsync`.
   - Note: the queue's `UpdateAsync` deliberately calls `SaveAsync` without a cancellation token, so a finished
     job is recorded during shutdown. Keep that: don't add timeouts that would swallow it.
3. **Model hookup** (the app owns its DbContext and migrations):
   - `modelBuilder.ApplyReportForgeJobs(schema: null, table: "ReportJobs")` extension, called from `OnModelCreating`.
   - `services.AddReportForgeEfCoreJobStore<TContext>()` registers `IReportJobStore` (singleton) with
     `TryAdd`-style semantics. It must be called **before** `AddBackgroundReportQueue`, matching the existing XML doc.
     Document that order, since a wrong order silently keeps the in-memory store. Consider a startup warning if
     `IReportJobStore` resolves to the in-memory type while the EF store was requested.
4. **Migrations:** the library ships none (provider-agnostic). Document `dotnet ef migrations add AddReportJobs`
   and include a reference SQL Server `CREATE TABLE` in the README.

## Known issues to handle or document
- **Multiple instances:** `ReportBackgroundWorker.StartAsync` fails every unfinished job with
  `CreatedAt < StartedAt`. With a shared DB, instance B starting would fail instance A's running jobs. Either
  document "one instance per database", or add an `InstanceId` column and have each instance fail only its own
  leftovers. **Recommend the `InstanceId` column** (small, cheap, makes shared DBs safe). Also note
  `FindAsync`/`WatchAsync` wake-ups are in-process only, so a watcher on instance B won't see A's changes
  until the next poll. For v1 document it as single-instance for live watching.
- **`ListAsync` loads everything:** used by the per-owner admission check (`ReportQueue.EnqueueAsync`), cleanup and
  startup. Retention bounds the table, so this is acceptable for v1. Follow-up: add optional filtered methods
  (e.g. `ListByOwnerAsync`, `ListExpiredAsync`) as default interface members to avoid a breaking change.
- **Provider quirks:** SQLite can't order/compare `DateTimeOffset` server-side. Either use a value converter to
  UTC ticks for non-SQL Server providers or document SQL Server/PostgreSQL as supported (tests cover SQL Server only,
  as elsewhere in this repo).
- **Error text** may contain internal details; keep the existing note on `ReportJob.Error`, and truncate to column length.

## Files
- New: `src/ReportForge.EntityFrameworkCore/Queue/ReportJobRecord.cs`, `EfReportJobStore.cs`,
  `ReportJobModelBuilderExtensions.cs`.
- Edit: `src/ReportForge.EntityFrameworkCore/EfCoreServiceCollectionExtensions.cs` (add
  `AddReportForgeEfCoreJobStore<TContext>`), `src/ReportForge.EntityFrameworkCore/README.md`.
- Edit docs: `src/ReportForge.Abstractions/ReportQueue.cs` (store doc comment), `docs/PROJECT_STRUCTURE.md`
  (line ~137 limitation, project table), `src/ReportForge/README.md`.
- Optional demo: `samples/ReportForge.DemoApp/Program.cs`, keeping the in-memory default, with an opt-in switch via config.

## Tests
- `tests/ReportForge.EntityFrameworkCore.Tests/` has `SqlServer.cs` / `SqlServerTests.cs` using
  `REPORTFORGE_TEST_SQL` and `docker-compose.sqlserver.yml`. Reuse that fixture to add `JobStoreTests.cs`:
  save/find round-trip, upsert transitions Queued→Running→Completed, list, remove, long-error truncation,
  concurrent saves for the same id.
- Integration: adapt `tests/ReportForge.IntegrationTests/QueueTests.cs` / `QueueStorageTests.cs` (which already inject
  custom stores via `QueueApp.StartAsync(..., store:)`) to run once against the EF store: enqueue → complete →
  download, then a "restart" (new host, same DB) shows the old Completed job and fails the stale Running one.

## Verification
1. `docker compose -f docker-compose.sqlserver.yml up -d --wait`, export `REPORTFORGE_TEST_SQL`.
2. `dotnet build ReportForge.sln` (warnings are errors) and `dotnet test`.
3. Manually: run the DemoApp with the EF store, hit `/queue/{name}`, restart the app, and confirm
   `/queue/jobs/{id}` still returns the state (the PDF too, since the file blob store persists under `App_Data`).

## Decision needed before coding (superseded by Phase 2 lease owner)
- Single-instance only (document) vs. add `InstanceId` now (recommended).

---

# Phase 2: Durable jobs (no job lost when the service stops)

## Why jobs are lost today (code trace)
- `ReportQueue.EnqueueAsync` writes the record to the store, then the work item (`QueuedReport(Job, Submission)`) to an
  in-memory `Channel`. The `Model`/`Json`/`Options` exist **only** in that channel.
- `ReportBackgroundWorker.ExecuteAsync` `finally` drains the channel and marks waiting jobs Failed ("The application
  stopped before the report finished."). `StartAsync` fails every unfinished job older than this run. A job that was
  `Running` at shutdown is also failed (`RenderAsync` catch, `stopped` branch).
- So a persistent record store alone only changes *what the failure looks like*. Durability needs the payload in the DB
  and a worker that takes work from the DB.

## Design
1. **Persist the payload with the job.** Add to `ReportJobs` (or a 1:1 `ReportJobPayloads` table, preferred so
   status queries and `ListAsync` never load big JSON): `Json` nvarchar(max), `OptionsJson` nvarchar(max). The payload is
   deleted when the job finishes, to save space and drop report data early.
   - `Json` submissions (all HTTP submissions, see `ReportQueueEndpoints`) are stored as is.
   - **`Model` (typed .NET object) submissions:** a `Type` cannot be safely persisted (deserializing a stored type name
     is a security risk and breaks across deployments). Decision: for durable mode, serialize `Model` with
     System.Text.Json at enqueue and render through the existing JSON path
     (`engine.RenderPdfFromJsonToStreamAsync`). To verify first: that typed `@model` templates are bound leniently from
     JSON (the EF README says JSON-filled models are lenient). If a model cannot be serialized, `EnqueueAsync`
     throws `ArgumentException` at submit time, not later. Document the difference.
   - `PdfRenderOptions` is a plain record (strings, bools, `TimeSpan?`, `PdfMargins`, tenant, watermark), so it
     serializes with System.Text.Json. Add a round-trip test to guarantee that.
2. **New optional contract (no break to existing stores).** In `ReportQueue.cs` add `IDurableReportJobStore :
   IReportJobStore` with:
   - `EnqueueAsync(job, payload)`: insert record and payload in **one transaction**.
   - `ClaimNextAsync(workerId, leaseDuration)`: atomically move one `Queued` job to `Running`, set `LeaseOwner`,
     `LeaseExpiresAt`, `Attempts++`, and return `(job, payload)` or null. Implement with a single
     `UPDATE ... OUTPUT` / `WITH (UPDLOCK, READPAST)` on SQL Server, or `FOR UPDATE SKIP LOCKED` on PostgreSQL
     (provider-specific raw SQL behind a small `IClaimStrategy`; the SQL Server one is built and tested first).
   - `RenewLeaseAsync(jobId, workerId, leaseDuration)`: heartbeat. Returns false if the lease was lost.
   - `CompleteAsync` / `FailAsync` (guarded by `LeaseOwner == workerId`, so a stale worker cannot overwrite a re-run job)
     and `ReleaseAsync` (back to `Queued`, used on graceful shutdown).
   - `RequeueExpiredAsync(now, maxAttempts)`: jobs `Running` with `LeaseExpiresAt < now` go back to `Queued`, or to `Failed`
     once `Attempts >= MaxAttempts` (poison-job guard).
3. **Worker changes** (`ReportBackgroundWorker`, `ReportQueue`). Keep the in-memory path when the store is not durable.
   - Durable mode: worker loops call `ClaimNextAsync`, so the channel is no longer the source of truth. Wake-up: after
     `EnqueueAsync`, signal in-process workers (a `SemaphoreSlim` or the existing `_changes` pattern) for low latency, plus a
     poll every `PollInterval` (default 2 s) so other instances' jobs and expired leases are picked up.
   - While rendering, a heartbeat task renews the lease every `LeaseDuration / 3`. If renewal returns false, cancel the render
     and discard the result (`blobs.DeleteAsync`), because another worker owns the job now.
   - **Graceful shutdown:** on `stoppingToken`, do not mark the job Failed. Cancel the render, call `ReleaseAsync` so it returns
     to `Queued` and is re-run at once after restart (attempt count not penalised for a clean stop). Remove the "Interrupted"
     failure path and the startup "fail everything older than StartedAt" sweep in durable mode.
   - **Crash / kill -9:** no release happens; the lease expires, `RequeueExpiredAsync` (run at startup and on each poll)
     returns the job to `Queued` and it re-runs, up to `MaxAttempts` (default 5), then Failed with a clear error.
   - **Idempotent re-runs:** a job may run more than once, so `blobs.WriteAsync` must overwrite by job id (the file store
     writes a temp file then moves it; confirm it replaces an existing file) and the PDF is only committed on success.
4. **Capacity and limits.** `Capacity` bounded the in-memory channel and so the memory held. In durable mode, enforce it as
   "max `Queued` rows" in `EnqueueAsync` (the existing `_admission` semaphore only serialises one process, so also check the
   count inside the insert transaction, or accept a small overshoot across instances and document it). Per-owner limits keep
   using the store; this is where the filtered query (`CountByOwnerAsync`) from "Known issues" should be added.
5. **Options** (`ReportQueueOptions`): `Durable` (bool, default false so existing behaviour is unchanged; set true
   by `AddReportForgeEfCoreJobStore<TContext>(durable: true)`), `LeaseDuration` (default 2 min), `PollInterval` (default 2 s),
   `MaxAttempts` (default 5). Validate all as positive, and `LeaseDuration > PollInterval`.
6. **Multi-instance becomes safe by construction.** The `InstanceId` decision from Phase 1 is replaced by the lease owner:
   instances only touch rows they have leased, and the startup sweep that failed other instances' running jobs is
   gone in durable mode. `WatchAsync` still wakes in-process only, so cross-instance watchers fall back to polling the store
   (`PollInterval`); add that fallback in `ReportQueue.WatchAsync` (wait on `changed` or a delay, whichever is first).

## Schema additions (ReportJobs)
`Attempts` int, `LeaseOwner` nvarchar(64) null, `LeaseExpiresAt` datetimeoffset null, plus index
`(State, LeaseExpiresAt)` for claiming and requeueing; payload table `ReportJobPayloads(JobId PK/FK cascade, Json, OptionsJson)`.
Add a `ReportJobState` value? Not needed: `Queued`/`Running` plus the lease columns cover it, which keeps the HTTP status shape unchanged.

## Files (in addition to Phase 1)
- Edit: `src/ReportForge.Abstractions/ReportQueue.cs` (`IDurableReportJobStore`, new options),
  `src/ReportForge/Queue/ReportQueue.cs` (durable enqueue, polling `WatchAsync`),
  `src/ReportForge/Queue/ReportBackgroundWorker.cs` (claim loop, heartbeat, release on stop, requeue sweep),
  `src/ReportForge/Queue/FileReportBlobStore.cs` (confirm/ensure overwrite on re-run),
  `src/ReportForge/Configuration/ReportQueueExtensions.cs` (option validation).
- New: `src/ReportForge.EntityFrameworkCore/Queue/ReportJobPayloadRecord.cs`, `DurableEfReportJobStore.cs` (or extend
  `EfReportJobStore`), `SqlServerClaimStrategy.cs`.
- Keep `InMemoryReportJobStore` non-durable and unchanged; the in-memory path stays as is.

## Tests (Phase 2)
- Unit/integration against SQL Server (existing `REPORTFORGE_TEST_SQL` fixture):
  - Claim is exclusive: N parallel claimers over M jobs, each job claimed exactly once.
  - **Graceful restart:** enqueue several slow jobs, stop the host mid-render, start a new host on the same DB: all jobs complete, none Failed,
    PDFs downloadable. (Extend `QueueApp` in `tests/ReportForge.IntegrationTests` to start a second host on the same store and blob folder.)
  - **Crash:** simulate by abandoning a host without shutdown (skip release, let lease expire with a short `LeaseDuration`): the job is re-run.
  - Poison job: renderer always throws, so the job is Failed after `MaxAttempts` with the error kept; no endless loop.
  - Stale worker cannot overwrite: complete with an old `LeaseOwner` is rejected.
  - Heartbeat keeps a long job (longer than `LeaseDuration`) from being stolen.
  - Model serialization: typed `Model` submit renders via JSON; unserializable model throws at enqueue; `PdfRenderOptions` round-trips.
- Existing queue tests must pass unchanged with `Durable = false`.

## Verification (Phase 2)
1. Start SQL Server (`docker-compose.sqlserver.yml`), run DemoApp with `AddReportForgeEfCoreJobStore<DemoDb>(durable: true)`.
2. Enqueue 5 reports with `/queue/{name}`, `Ctrl+C` while some are Running, restart: all reach `Completed`.
3. `kill -9` the process mid-render, restart: after `LeaseDuration` the job is re-run and completes.
4. `dotnet build ReportForge.sln` and `dotnet test` (warnings are errors).

## Decisions (settled)
- **Typed `Model` in durable mode:** serialized to JSON at enqueue and rendered through the JSON path. A model that cannot be
  serialized is rejected at submit time.
- **`MaxAttempts` default: 5.** Lease length stays 2 minutes. Only crashes and lease losses count as attempts; a clean
  shutdown release does not.
- **Run once.** Required outcome: each job produces exactly one result, and a job is never lost. Exactly-once *execution* cannot be
  guaranteed when a process dies mid-render (the database cannot tell "died before the PDF" from "died after it"), so the
  design guarantees exactly-once *outcome*, and keeps real re-runs as rare as possible:
  1. **Clean stop does not re-run.** On shutdown, stop claiming new jobs and let running renders finish within the host's
     shutdown timeout (set `HostOptions.ShutdownTimeout` to at least `PdfTimeout`, documented, and validated at startup with a warning).
     Only a render that cannot finish in time is released to `Queued`, and its partial output is discarded.
  2. **One committed result (fencing).** Completion is a single conditional update, `WHERE Id = @id AND LeaseOwner = @worker
     AND State = Running`. Whichever worker commits first wins. A stale worker's commit affects 0 rows, so it deletes its own
     PDF and never overwrites the winner, and the job is never recorded Completed twice.
  3. **Crash recovery re-renders only if no result was committed.** Before a lease-expired job is requeued, check the blob
     store: if the PDF for that job id already exists (the process died after writing the PDF, before recording completion),
     mark the job Completed from that file (size from the blob) instead of rendering again. Blob writes are
     temp-file-then-move, so a PDF that exists is complete.
  4. **What remains:** a crash in the middle of rendering means that render's work is lost and the job runs again from the
     start. That is the price of "never lose a job". If it must never run twice even then, the alternative is at-most-once
     (mark such jobs Failed and let the caller resubmit); offer it as `ReportQueueOptions.OnCrash = Requeue | Fail`,
     default `Requeue`, and note that `Fail` contradicts "no job lost".
- **Tests added for this:** two workers racing to complete the same job (one wins, one PDF, one Completed record);
  crash after PDF written but before recording (job becomes Completed with no second render, verified by a counting
  renderer); clean stop with a render shorter than `ShutdownTimeout` (renders once, never re-queued).
