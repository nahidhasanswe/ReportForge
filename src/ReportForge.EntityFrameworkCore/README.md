# AspNet.Core.ReportForge.EntityFrameworkCore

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
