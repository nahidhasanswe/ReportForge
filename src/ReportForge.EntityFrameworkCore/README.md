<p align="center">
  <img src="https://raw.githubusercontent.com/nahidhasanswe/ReportForge/develop/assets/logo/logo-mark-512.png" alt="ReportForge" width="96">
</p>

# AspNet.Core.ReportForge.EntityFrameworkCore

> **Beta.** `0.1.0-beta.2` is a pre-release: the API can still change before 1.0. Install with `--prerelease`, for example
> `dotnet add package AspNet.Core.ReportForge.EntityFrameworkCore --prerelease`.

Fills ReportForge reports from stored procedures, using your `DbContext`'s connection and transaction.
Tested with SQL Server 2025.

## Install

    dotnet add package AspNet.Core.ReportForge.EntityFrameworkCore
    dotnet add package AspNet.Core.ReportForge.Playwright
    dotnet add package Microsoft.EntityFrameworkCore.SqlServer

## Set up
```csharp
using Microsoft.EntityFrameworkCore;
using AspNet.Core.ReportForge;

builder.Services.AddDbContext<AppDb>(o => o.UseSqlServer(builder.Configuration.GetConnectionString("Default")));
builder.Services.AddReportForge().AddPlaywrightPdfConverter();
builder.Services.AddReportForgeEfCore<AppDb>(allowSpExecutionInPreview: builder.Environment.IsDevelopment());
```

## Describe the procedure
`Reports/Invoice/Invoice.sp.json`, beside `Invoice.cshtml`:
```json
{
  "storedProcedure": "dbo.usp_GetInvoice",
  "parameters": { "InvoiceId": 1042 },
  "resultSets": [
    { "name": "Header", "singleRow": true },
    { "name": "Items" }
  ]
}
```
The template then reads `@Model.Header.Number` and `@foreach (var item in Model.Items)`. Without `resultSets` the
model has `Rows` and `RowCount`.

## Render
`procedures` is an injected `IStoredProcedureExecutor`:
```csharp
byte[] pdf = await reports.RenderPdfFromSpAsync(procedures, "Invoice/Invoice.cshtml", new { InvoiceId = id });
await reports.RenderPdfFromSpToStreamAsync(procedures, "Invoice/Invoice.cshtml", destination, new { InvoiceId = id });
var data = await procedures.ExecuteAsync("dbo.usp_GetInvoice", new { InvoiceId = id },
    [ResultSet.Single("Header"), ResultSet.List("Items")]);
```

## Rules
- **Check access yourself.** The library does not know who may see which invoice, and does not pass the tenant to
  the procedure.
- The `parameters` in the file are only for previews; rendering sends exactly what you pass.
- Property names are the column names, case-sensitive in dynamic templates. Nulls are null, `date` is `DateOnly`,
  a repeated column becomes `Id_1`.
- A template with `@model` is filled by name, ignoring letter case, as System.Text.Json does. A column is needed for
  whatever the type marks `required`, for a constructor parameter that cannot be null and has no default, and for a
  public settable property of a value type that cannot be null. Anything nullable is optional. Private setters, fields
  and computed properties are not filled. **Run SP** checks the fit against the report's own template, not a tenant's override, and if that check
  itself cannot render it logs a warning.
- That applies when the data is passed as an object (`RenderPdfFromSpAsync`, `ExecuteAsync`). Data turned into JSON
  first (`ExecuteJsonAsync`) fills a model leniently: a misspelt column stays zero.
- With SQL Server, `DateTime` parameters are sent as `datetime2`. JSON numbers become `int`, `long` or `decimal`;
  one beyond `decimal` (such as `1e30`) is a `ReportDataException` naming the parameter. Whether a value fits the
  procedure's own parameter type is for the database to say, and **SQL Server silently cuts text longer than a
  `varchar(n)` or `nvarchar(n)` parameter** (`@Name varchar(5)` given `abcdefgh` receives `abcde`).
- A column the provider cannot read, such as `geography`, `geometry` or `hierarchyid` (they need
  `Microsoft.SqlServer.Types`), is a `ReportDataException` naming the column. Convert it in the procedure, for
  example `CAST(Place AS nvarchar(max))`.
- Cancelling the token while a procedure runs throws `OperationCanceledException`, not the provider's error.
- `AddReportForgeEfCore<T>` serves one `DbContext`: calling it for a second, different context type throws.
- A wrong number of result sets, or two rows for a single one, is an error (`ReportDataException`).
- Output parameters are not returned, and all rows are held in memory.

**Dates:** the database gives dates, but sample data gives text, so `.ToString("d")` works in the application and
fails in the studio with a dynamic model. Use a typed model for reports that format dates.

## Start a `.sp.json` from a procedure
Inject `ISpSchemaInspector` and call `await inspector.ScaffoldAsync("dbo.usp_GetInvoice")` (SQL Server only).

## Run SP in the preview studio
Shown when `allowSpExecutionInPreview` is true, in Development only. Only the report's own procedure runs, with any
parameter values, so **everyone who can use the studio can read what it returns**. Changes are rolled back, and on
SQL Server the preview opens a second, inner transaction, so a single `COMMIT` inside the procedure only closes that
one. A procedure that commits more than once, loops until `@@TRANCOUNT` is 0, or acts outside the database (linked
servers, files, messages) still makes its changes permanent; prefer a read-only database login.
**Save sample to disk** afterwards would write real data into your repository.

## Licence
MIT. Copyright (c) 2026 Nahid Hasan.

## Excel reports from the database
With the Excel package (`AddExcelReports()`), the same stored procedures and queries feed `.xlsx` templates:
```csharp
// A procedure named in Sales/Summary.sp.json; its result sets (Header, Lines, ...) are what the template reads.
var xlsx = await excel.RenderExcelFromSpAsync(executor, "Sales/Summary.xlsx", new { Year = 2026 });

// A procedure by name, with the result sets declared in code.
var xlsx2 = await excel.RenderExcelFromProcedureAsync(executor, "dbo.usp_Summary", "Sales/Summary.xlsx",
    new { Year = 2026 }, [ResultSet.Single("Header"), ResultSet.List("Lines")]);

// A query: the rows are the list `Rows` in the template (`{{#Rows}}`), the header's members sit beside it.
var xlsx3 = await db.Products.OrderBy(p => p.Name).ToExcelReportAsync(excel, "Products.xlsx", new { Title = "Stock" });
```
Reading stops one row past the engine's `MaxRows`, and the report is refused with `ReportLimitExceededException` instead of loading
everything first. Queries run without change tracking and keep the context's global query filters. The render timeout also cancels the
database call. Procedure names given in code must be identifiers (`name`, `schema.name`, or in square brackets).

### Large exports
For hundreds of thousands of rows, mark the template as an export with a file beside it, `Stock.xlsx.meta.json`: `{ "mode": "stream" }`.
The template has one sheet: a header (copied with its styles) and one row of placeholders, one per cell (`{{Name}}`, `{{Price:#,##0.00}}`).
```csharp
await db.Products.OrderBy(p => p.Name).ExportToExcelAsync(exporter, "Stock.xlsx", Response.Body);   // IExcelExportEngine
```
Rows are written as they are read, so memory stays flat (500,000 rows of 10 columns took about 3.5 seconds and 22 MB more than idle in our
measurement). `MaxOutputBytes` (default 50 MB, which 500,000 such rows nearly fill: raise it for bigger exports) limits the compressed file.
**Carried into an export:** the sheet's name and visibility, styles and theme, column widths, frozen panes and other sheet views, header rows
(with their merged cells, and empty rows between them and the placeholder row), the auto filter (widened to the last row), print options,
margins, page setup and header/footer. **Not carried:** conditional formats, data validations, hyperlinks, defined names (so print titles and
named ranges), images, charts, tables, totals or notes below the placeholder row (refused), comments, document properties and any other part
of the template. Limits: `MaxStreamingRows` (default 1,000,000), `MaxOutputBytes` (compressed file, default 50 MB) and
`MaxStreamingUncompressedBytes` (sheet XML before compression, default 1 GB, so that repetitive data cannot make a small file that is huge
when opened). Text with a lone surrogate is refused with `ReportModelException` naming the row and column, not changed.

## Keep background jobs in the database
By default the background report queue forgets its jobs when the application stops. To keep them in your database:
```csharp
builder.Services.AddDbContext<AppDb>(o => o.UseSqlServer(connectionString));
builder.Services.AddReportForgeEfCoreJobStore<AppDb>(durable: true);   // before AddBackgroundReportQueue
builder.Services.AddReportForge().AddPlaywrightPdfConverter().AddBackgroundReportQueue();

// In AppDb:
protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyReportForgeJobs();
```
Then `dotnet ef migrations add AddReportJobs` and apply it: the library creates no tables. `ApplyReportForgeJobs` takes an
optional schema and table names (default `ReportJobs` and `ReportJobPayloads`).

**Upgrading from a version without Excel jobs:** `ReportJobs` gained a `Format` column (`int`, not null, default `1`, which is PDF).
Run `dotnet ef migrations add AddReportJobFormat` and apply it: existing rows get the default and stay PDF. Apply it before
the new version starts, since the application writes the column. Excel jobs are `2`.

**`durable: false` (the default)** keeps the records only: state, size, error, download link. A job that has not finished when
the application stops is reported as failed after it starts again, and does not run again. Works with any relational provider.

**`durable: true`** makes the database the queue, so no job is lost when the application stops or crashes (SQL Server):
- Each job's data is stored with it until it finishes, then deleted. A model passed as an object is stored as JSON and the
  report is rendered from that JSON, so it is bound as `Json` is. A model that cannot be serialized is refused when queued.
- **Stopping the application:** workers stop taking jobs and let what is printing finish, for as long as the host waits
  (`HostOptions.ShutdownTimeout`, 30 seconds by default; raise it to at least `ReportQueueOptions.PdfTimeout` and a
  warning at startup tells you if it is lower). A report still printing after that is given back to the queue, and the
  next run prints it again. This does not count against its attempts.
- **A crash:** a worker holds a job on a lease (`LeaseDuration`, 2 minutes) that it renews while printing. If it dies, the
  lease runs out and the job is queued again, up to `MaxAttempts` (5) times, then it is failed. Lease times come from the
  database's clock.
- **Several application instances** can share the database: each job is taken by one worker only, and a worker that lost
  its lease cannot overwrite the result of the one who has the job now. The PDFs must then be in a store they all reach
  (`IReportBlobStore`); the default is a folder on local disk.
- Failed because of the report itself (a missing template, an error while printing) is final, not retried.
- A job is printed twice only if the application dies *while* printing it, before the PDF is stored. If it dies after the
  PDF is stored but before saying so, the next run finds the PDF and records the job as completed without printing it
  again. The result is recorded once, and the PDF is written under the job's id.
- A custom `IReportBlobStore` should override `GetLengthAsync` if opening a stored PDF just to measure it is costly.
- Needs `AddReportForgeEfCoreJobStore` **before** `AddBackgroundReportQueue`. With `Durable` set and a store that is not
  durable, the application refuses to start rather than lose jobs without saying so.
- Report data is held in the database while a job waits or runs. Protect it like the reports themselves.

Tested with SQL Server 2025. Errors longer than 2000 characters are cut.
