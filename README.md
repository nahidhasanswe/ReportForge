<p align="center">
  <img src="assets/logo/logo-horizontal.svg" alt="ReportForge" width="360">
</p>

<p align="center">
  <a href="https://github.com/nahidhasanswe/ReportForge/actions/workflows/ci.yml"><img src="https://github.com/nahidhasanswe/ReportForge/actions/workflows/ci.yml/badge.svg?branch=main" alt="Tests"></a>
  <a href="https://www.nuget.org/packages/AspNet.Core.ReportForge"><img src="https://img.shields.io/nuget/vpre/AspNet.Core.ReportForge?label=nuget" alt="NuGet"></a>
  <a href="https://www.nuget.org/packages/AspNet.Core.ReportForge"><img src="https://img.shields.io/nuget/dt/AspNet.Core.ReportForge" alt="Downloads"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT licence"></a>
  <img src="https://img.shields.io/badge/.NET-10-512bd4" alt=".NET 10">
</p>

# ReportForge

Renders Razor report templates from a folder, or compiled `.razor` components, to HTML and PDF in ASP.NET Core
(.NET 10). Includes a live preview studio, background rendering, stored procedure support and a checker for CI.

> **Beta.** All eight packages are released together as `0.1.0-beta.2`. The API can still change before 1.0.

**Contents:** [Getting started](#getting-started) · [Templates](#templates) · [PDF](#pdf) ·
[Gotenberg](#gotenberg-instead-of-in-process-chromium) · [Excel](#excel) · [Razor components](#razor-components) ·
[Stored procedures](#stored-procedures) · [Tenants](#tenants) · [Background reports](#background-reports) ·
[Preview studio](#preview-studio) · [CI checks](#checking-reports-in-ci) · [Working on this repository](#run) ·
[Licence](#licence)

| Package | Contains | Add it when |
| :--- | :--- | :--- |
| [`AspNet.Core.ReportForge.Abstractions`](https://www.nuget.org/packages/AspNet.Core.ReportForge.Abstractions) <br> ![NuGet](https://img.shields.io/nuget/vpre/AspNet.Core.ReportForge.Abstractions?label=) | Interfaces and options, trim and AOT safe | A library only needs the contracts |
| [`AspNet.Core.ReportForge`](https://www.nuget.org/packages/AspNet.Core.ReportForge) <br> ![NuGet](https://img.shields.io/nuget/vpre/AspNet.Core.ReportForge?label=) | Razor rendering, report catalog, preview studio | You render HTML |
| [`AspNet.Core.ReportForge.Playwright`](https://www.nuget.org/packages/AspNet.Core.ReportForge.Playwright) <br> ![NuGet](https://img.shields.io/nuget/vpre/AspNet.Core.ReportForge.Playwright?label=) | PDF output with headless Chromium (includes `AspNet.Core.ReportForge`) | You render PDF |
| [`AspNet.Core.ReportForge.Gotenberg`](https://www.nuget.org/packages/AspNet.Core.ReportForge.Gotenberg) <br> ![NuGet](https://img.shields.io/nuget/vpre/AspNet.Core.ReportForge.Gotenberg?label=) | PDF output through a Gotenberg server (includes `AspNet.Core.ReportForge`) | Chromium should run in its own container, or you need PDF/A |
| [`AspNet.Core.ReportForge.Mcp`](https://www.nuget.org/packages/AspNet.Core.ReportForge.Mcp) <br> ![NuGet](https://img.shields.io/nuget/vpre/AspNet.Core.ReportForge.Mcp?label=) | Development-only endpoint for AI coding assistants | An assistant should render and check your reports |
| [`AspNet.Core.ReportForge.Authentication`](https://www.nuget.org/packages/AspNet.Core.ReportForge.Authentication) <br> ![NuGet](https://img.shields.io/nuget/vpre/AspNet.Core.ReportForge.Authentication?label=) | API key, Basic, JWT and OIDC sign-in, and policies for the studio, queue and MCP endpoints | You expose any of those outside Development |
| [`AspNet.Core.ReportForge.Excel`](https://www.nuget.org/packages/AspNet.Core.ReportForge.Excel) <br> ![NuGet](https://img.shields.io/nuget/vpre/AspNet.Core.ReportForge.Excel?label=) | `.xlsx` output from Excel templates, large exports, studio preview (includes `AspNet.Core.ReportForge`) | You render Excel |
| [`AspNet.Core.ReportForge.EntityFrameworkCore`](https://www.nuget.org/packages/AspNet.Core.ReportForge.EntityFrameworkCore) <br> ![NuGet](https://img.shields.io/nuget/vpre/AspNet.Core.ReportForge.EntityFrameworkCore?label=) | Data from stored procedures (includes `AspNet.Core.ReportForge`) | Your reports read from a database |

Each package has its own guide: [Abstractions](src/ReportForge.Abstractions/README.md) ·
[core](src/ReportForge/README.md) · [Playwright](src/ReportForge.Playwright/README.md) ·
[Gotenberg](src/ReportForge.Gotenberg/README.md) · [EF Core](src/ReportForge.EntityFrameworkCore/README.md) ·
[MCP](src/ReportForge.Mcp/README.md) · [Authentication](src/ReportForge.Authentication/README.md) ·
[Excel](src/ReportForge.Excel/README.md).

## Getting started
The packages are on [nuget.org](https://www.nuget.org/packages?q=AspNet.Core.ReportForge) as pre-releases, so add `--prerelease`:

    dotnet add YourApp package AspNet.Core.ReportForge.Playwright --prerelease

To build them from source instead, `tools/pack.sh` writes the packages to `artifacts/`; add that folder as a package source:

    tools/pack.sh
    dotnet nuget add source "$PWD/artifacts" --name reportforge-local     # once

Then follow "Your first report" in the [core package guide](src/ReportForge/README.md#your-first-report), or run
the demo ([Working on this repository](#run)).

```csharp
builder.Services.AddReportForge(o => o.ReportsDirectory = "Reports")
    .AddPlaywrightPdfConverter();   // extra Chromium arguments: o => o.BrowserArguments.Add("...")

string html = await engine.RenderHtmlAsync("Invoice/Invoice.cshtml", model);
byte[] pdf  = await engine.RenderPdfAsync("Invoice/Invoice.cshtml", model);
byte[] same = await engine.RenderPdfFromJsonAsync("Invoice/Invoice.cshtml", json);
```

Chromium must be installed once per machine: call `ReportForgeBrowser.Install()`
(on Linux, `Install(withSystemDependencies: true)` as root).

**Templates are executable C#. Only trusted developers may write to the reports directory.**

Without a PDF converter the PDF methods throw. To use another one, register your own `IPdfConverter`
(it can load report files through `IReportAssetProvider`). Other report formats can be added with `IReportRenderer`.

## Templates
- A template with `@model T` gets a `T`; without it, `Model` is dynamic.
- `AddReportForge` compiles templates with MVC's Razor, so it calls `AddControllersWithViews` and
  `AddRazorRuntimeCompilation` on your host: your own MVC views are then compiled at run time too, and MVC settings
  are shared. Its options are validated when the host starts.
- **JSON for a typed `@model` must be complete.** The `...FromJson...` methods, queue payloads and `ReportVerifier`
  apply the same rules as for object data (see [Stored procedures](#stored-procedures)): a constructor value, a
  `required`/`[JsonRequired]` member, or a settable value-type property (`int`, `decimal`, `DateTime`, ...) that is
  missing is an error, never a 0 on the document. Members the model does not have are ignored, except that
  `ReportVerifier` also rejects them (`RenderOptions.JsonBinding = JsonModelBinding.Exact`) so a misspelt column in a
  `.sample.json` fails CI. The studio previews with `JsonModelBinding.Lenient`, so hand-typed samples can be tried
  piece by piece; set it yourself on `RenderOptions` only where you want that, never for documents that matter.
- **Dynamic `@model` from JSON:** every number is a `decimal` (`7` and `7.0` both divide as `7 / 2 = 3.5`; money keeps its
  digits). A number that is not finite or has more than 28 digits is an error, not an infinity or a rounded value.
  Code that needs an `int` from `Model.count` has to cast it: `(int)Model.count`.
- **Dates in typed JSON:** a `DateTime` keeps the clock time as written (`2024-03-05T23:30:00-05:00` is 23:30, not
  server time); a trailing `Z` gives `DateTimeKind.Utc`, anything else has no kind. Prefer `DateTimeOffset` when the
  offset matters.
- **Structs** are filled through settable properties only. A struct that has nothing settable (values set by a constructor,
  get-only properties or public fields) can never be filled from data, and is an error instead of silent zeros; use a class
  or record, or give it settable properties. `KeyValuePair`, `Point` and structs with settable properties are fine. Private
  setters and fields of classes are not filled, as for any JSON.
- A `.razor` report whose `Model` parameter is a value type needs a model: passing `null` is an error, as for `.cshtml`.
- Layouts and partials can be named (`_Layouts/`, `_Partials/`, or the report's own folder) or given as a relative path.
- A report cannot use the host application's own `Views/Shared` partials by name.

## PDF
- **Assets:** reference files relative to the report (`Invoice.css`) or from the reports root (`/_Assets/logo.svg`).
  Only stylesheets, scripts, images and fonts are served.
- **Page size and margins:** set them with CSS `@page`; they win over the options below.
- **Page numbers:** either CSS margin boxes (`@page { @bottom-right { content: counter(page) } }`,
  written `@@page` and `@@bottom-right` inside `.cshtml`) or `PdfRenderOptions.HeaderHtml` / `FooterHtml`.
- **Other sites** are blocked unless the host name is in `ReportForgeOptions.AllowedHosts`.
- **JavaScript** is off unless `PdfRenderOptions.EnableJavaScript` is set.
- **Limits:** `MaxConcurrentPdfRenders` (default 4) and `PdfTimeout` (default 30s).

## Gotenberg instead of in-process Chromium
```csharp
builder.Services.AddReportForge()
    .AddGotenbergPdfConverter("http://gotenberg:3000", o => { o.Username = user; o.Password = password; });

byte[] archive = await engine.RenderPdfAsync("Invoice/Invoice.cshtml", model, new PdfRenderOptions { PdfA = "PDF/A-2b" });
```
Run the server with at least these options, and the `GOTENBERG_API_BASIC_AUTH_USERNAME` and
`GOTENBERG_API_BASIC_AUTH_PASSWORD` environment variables:

    gotenberg --api-enable-basic-auth --chromium-deny-private-ips=true --api-disable-download-from=true
              --webhook-disable=true --api-timeout=300s

- **Gotenberg receives your reports and their data.** Keep it on a private network, use HTTPS across any other,
  and do not expose it to the internet.
- `--api-timeout` (default 30s) must be at least as long as `PdfTimeout`, and the queue's 5 minutes if you use it.
- With `--chromium-deny-private-ips`, an internal host in `AllowedHosts` also needs `--chromium-allow-list`.
- Referenced files are uploaded with the document: stylesheets, `src` of images and scripts, and CSS `url()`.
  `srcset`, `<object data>` and paths built by scripts are **not** found.
- Scripts and other sites are blocked by a Content Security Policy added to each document. With scripts off,
  frames and `<object>` are blocked too. A policy cannot stop a page navigating, so a document (or header or
  footer) with a `<meta http-equiv="refresh">` to anywhere but an allowed host is **refused** with a
  `ReportPdfException`, before anything is sent.
- Fonts that are not in your reports come from the server's image, so output can differ from your machine.
- Renders with `EnableJavaScript` are refused unless `GotenbergPdfOptions.AllowJavaScript` is set, because a
  script can navigate anywhere the server can reach. Restrict the server before opting in; see the
  [package guide](src/ReportForge.Gotenberg/README.md#javascript).
- `PdfA` is passed to Gotenberg. Check the result with a validator such as veraPDF if you depend on it.
- Tested with Gotenberg 8.40.

## Excel
`AspNet.Core.ReportForge.Excel` renders `.xlsx` reports from an `.xlsx` template and the same kind of model as a Razor
report (a .NET object or JSON). Design it in Excel, put `{{Customer.Name}}` in a cell, repeat rows with `{{#Items}}` and
`{{/Items}}`, keep a `.sample.json` beside it.

```csharp
builder.Services.AddReportForge(o => o.ReportsDirectory = "Reports")
    .AddExcelReports(x => x.MaxConcurrentRenders = 2);

await excel.RenderExcelToStreamAsync("Sales/MonthlySummary.xlsx", response.Body, model);   // IExcelReportEngine
```

- **Engine:** [ClosedXML](https://github.com/ClosedXML/ClosedXML) with a small template layer of our own. It does not use
  ClosedXML.Report, because that evaluates template expressions at run time. Here a placeholder is only a lookup in the
  model, and values are always written as typed cells, so data such as `=HYPERLINK(...)` can never become a formula.
- **Templates:** same path, tenant and reload rules as `.cshtml`. Not supported: pivot tables, nested or grouped regions, subtotals.
- **JSON binding:** `Complete`, `Exact` and `Lenient` mean what they mean for Razor.
- **Numbers and dates:** a `decimal` with more than 15 significant digits is written as text unless you choose otherwise, never
  silently rounded. A `DateTimeOffset` is written as its local time by default. An ISO date in JSON becomes a date in a cell formatted as one.
- **Limits, on by default:** rows, cells, template, JSON and output size, concurrent renders and render time. Templates are checked
  before they are opened: zip bombs, macros, external links and embedded objects are refused.
- **Studio:** list, sheet preview, contract panel, sample generator, strict check and download, in `/report-studio`. With editing on (`StudioAllowEditing`, Development only) you can also **upload** a workbook: replace the open template, or add a new one.
- **Background queue:** `.xlsx` reports queue like PDFs, with their own `ExcelTimeout`.
- **CI and assistants:** `ReportVerifier` checks Excel reports strictly (and can compare with `Name.expected.xlsx`); the MCP server has `render_excel`, and in Development (when switched on) tools to read, edit and upload Excel templates.
- **Databases:** stored procedures and queries feed templates through the [EF Core package](src/ReportForge.EntityFrameworkCore/README.md).
- **Large exports:** mark a template with `Name.xlsx.meta.json` containing `{ "mode": "stream" }` and export rows one at a time with flat memory.

The package guide has the full syntax, options and security notes: [src/ReportForge.Excel/README.md](src/ReportForge.Excel/README.md).

## Razor components
Compiled `.razor` components can be reports too, with compile-time checks and reusable parts.

```csharp
builder.Services.AddReportForge()
    .AddPlaywrightPdfConverter()
    .AddRazorReport<MonthlySummaryReport>("Monthly/Summary.razor");

byte[] pdf = await engine.RenderPdfAsync("Monthly/Summary.razor", summary);
```
- The model arrives in a `[Parameter]` property named `Model`. `@layout` and child components work, and
  components can `@inject` services.
- Keep components in the project, not in `Reports/`: they are compiled by the build, so changes need a rebuild
  or `dotnet watch`.
- Relative addresses and `{name}.sample.json` are looked up in the matching folder of `Reports/`
  (`Reports/Monthly/` here). Scoped `.razor.css` files are not applied; link a stylesheet instead.
- With `@inject ReportRazorHelper Report`, use `@Report.QrCodeMarkup(...)` instead of `QrCode`.
- Tenants replace a component's stylesheets and images, not the component; read `Report.Tenant` to vary content.
- The studio previews components, and can edit their source: see below.

### Editing components in the studio
```csharp
builder.Services.AddReportForge(o =>
{
    o.StudioAllowEditing = builder.Environment.IsDevelopment();
    o.StudioComponentsDirectory = "Components";   // folder with your .razor files, from the content root
});
```
```bash
DOTNET_WATCH_RESTART_ON_RUDE_EDIT=true dotnet watch
```
- The `.razor` files appear under **Component source**. Choosing a component report opens the file named after
  its component class.
- A component is compiled, so saving only changes the source. Under `dotnet watch` the studio refreshes once the
  change is applied, by hot reload or by a restart. Without it, restart the application yourself.
- If the code does not compile, the preview keeps the last good version and the error is in the `dotnet watch`
  terminal, not in the editor.
- The environment variable above lets `dotnet watch` restart without stopping to ask.
- The folder must be part of the project you are running. A published application has no source to edit.
- The studio page is left without a closing body tag, so that `dotnet watch` does not add its reload script to
  it: a reload would lose unsaved edits.
- Native AOT is not supported: the library depends on MVC.

## Stored procedures
```csharp
builder.Services.AddDbContext<AppDb>(o => o.UseSqlServer(connectionString));
builder.Services.AddReportForgeEfCore<AppDb>(allowSpExecutionInPreview: builder.Environment.IsDevelopment());

// procedures is an injected IStoredProcedureExecutor
byte[] pdf = await engine.RenderPdfFromSpAsync(procedures, "Invoice/Invoice.cshtml", new { InvoiceId = id });
```
`Invoice/Invoice.sp.json`, beside the report:
```json
{
  "storedProcedure": "dbo.usp_GetInvoiceReport",
  "parameters": { "InvoiceId": 1042 },
  "resultSets": [ { "name": "Header", "singleRow": true }, { "name": "Items" } ]
}
```
- Without `resultSets` the model has `Rows` and `RowCount`. With it, `Header` is one object or null and `Items`
  is always a list. A different number of result sets, or two rows for a single one, is an error.
- Property names are the column names, case-sensitive in dynamic templates. Nulls are null, `date` columns are
  `DateOnly`, a repeated name becomes `Id_1`.
- A template with `@model` gets its type filled by name, ignoring letter case, as System.Text.Json does: public
  settable properties, and the constructor for records. These also need a column, on top of anything marked
  `required` or `[JsonRequired]`:
  - a constructor parameter that has no default and cannot be null (code without nullable annotations counts as not
    null);
  - a public settable property of a value type that cannot be null, such as `int`, `decimal` or `DateTime`. A
    starting value such as `= 1` does not make it optional.
- Anything nullable is optional, so a misspelt optional column prints blank. Mark a property `[JsonIgnore]` to leave it
  out. Private setters, fields and computed properties are not filled, as for any JSON.
- This checking applies to data passed as objects, as the procedure methods do, and to JSON used for real rendering
  (`...FromJson...`, queue payloads, `ReportVerifier`). The studio fills a model leniently so that samples can be explored:
  what is absent stays zero there. **Run SP** in the studio reports what the application would meet.
- With SQL Server, `DateTime` parameters are sent as `datetime2`.
- **Dates in dynamic templates:** the database gives real dates, but the studio and `.sample.json` give text, so
  `@Model.Header.IssuedOn.ToString("d")` fails there. Use a typed model for reports that format dates.
- The `parameters` in the file are **only for previews**. `RenderPdfFromSpAsync` sends what you pass and nothing else.
- **Check access yourself.** The library does not know who may see which invoice, and does not tell the
  procedure the tenant.
- The procedure runs on your context's connection and inside its current transaction. Output parameters are not
  returned. All rows are held in memory.
- `ISpSchemaInspector.ScaffoldAsync("dbo.usp_X")` returns a starting `.sp.json` (SQL Server only).
- Tested with SQL Server only.

**Run SP in the studio** fills the sample data from the database. It needs `allowSpExecutionInPreview` and the
Development environment. Only the report's own procedure can be run, but with any parameter values, so anyone who
can use the studio can read what those procedures return. Changes are rolled back (on SQL Server inside a second, inner
transaction, so one `COMMIT` in the procedure does not make them permanent), except what a procedure commits
repeatedly or does outside the database; use a read-only login where you can. **Save sample to disk** afterwards would
write real data into your repository.

## Tenants
```csharp
await engine.RenderPdfAsync("Invoice/Invoice.cshtml", model, new PdfRenderOptions { Tenant = user.TenantKey });
await engine.RenderHtmlAsync("Invoice/Invoice.cshtml", model, new RenderOptions { Tenant = user.TenantKey });
```
For tenant `acme`, a file in `_Tenants/acme/` replaces the shared file with the same path: templates, layouts,
partials, stylesheets, images and fonts. Everything else comes from the shared folders. A replacement template also
inherits the `_ViewImports.cshtml` and `_ViewStart.cshtml` of its folder in the shared reports (unless the tenant
folder has its own); top-level ones apply as usual.
- **Take the tenant from the signed-in user.** The library keeps a render inside its own tenant's folder, but it
  cannot know who may use which tenant.
- To let a tenant replace a layout or partial, refer to it by name (`Layout = "_Frame"`, `PartialAsync("_Foot")`),
  not by path.
- Templates are still C#: tenants must not be able to write these files themselves.

## Template helpers
Add `@inject AspNet.Core.ReportForge.ReportRazorHelper Report` to `Reports/_ViewImports.cshtml`.
- `<img src="@Report.ImageBase64("_Assets/logo.png")">` embeds an image; the path starts at the reports folder.
- In a unit test of your own component or code, create the helper with
  `ReportRazorHelper.Create(assetProvider, tenant)` (it is otherwise only built by the engine).
- `@Report.QrCode(Model.Url, size: 110)` draws a QR code as inline SVG.
- Page numbers: CSS counters in the report, or `PdfPageFields.PageNumber` / `TotalPages` inside
  `PdfRenderOptions.HeaderHtml` / `FooterHtml`.

## Watermarks, self-contained HTML, reloading
- `RenderOptions.Watermark = "DRAFT"` prints it diagonally on every page; `ReportForgeOptions.Watermark` sets one
  for all renders. It is a visual mark, not protection: it can be removed from a PDF.
- `InlineLocalAssets` (option or per render) puts local CSS, images and fonts inside the HTML, for example for
  email. It handles `<link rel="stylesheet">`, image `src`, video posters, SVG `image`, and CSS `url()` and `@import`; scripts, `srcset` and SVG `use` are not
  inlined.
- `ReloadMode = TemplateReloadMode.OnDemand` stops the background file watching and checks files when they are
  rendered. The default is `Watch`. In this mode a file saved in the instant between a template being read and its
  time stamp being noted can be missed until it is saved again.
- Linked (symbolic) folders are followed only a few levels deep and up to 200 different targets (400 links in all);
  beyond that the watcher logs one warning and does not watch the rest.

## Large and combined documents
```csharp
// To a file or response body, without building a byte[] of the PDF.
await engine.RenderPdfToStreamAsync("Statement.cshtml", destination, model, cancellationToken: ct);

return Results.Stream(body => engine.RenderPdfToStreamAsync("Statement.cshtml", body, model, cancellationToken: ct),
    "application/pdf");

byte[] bundle = await engine.RenderMergedPdfAsync(
[
    new ReportPart("Invoice/Invoice.cshtml", invoice),
    new ReportPart("Ticket/EventTicket.cshtml") { Json = ticketJson },
], ct);
```
- The PDF is printed to a temporary file first, readable only by the application's user and deleted
  afterwards. The temporary folder must be writable. A failed render writes nothing to your stream, and a slow
  download does not occupy a render slot.
- **Streaming covers the PDF coming out, not what goes in.** The HTML and every image, font and stylesheet still
  pass through the application's memory, many times their size. Compress large images.
- Merging holds all parts in memory and renders them one at a time. Parts keep their own page size. Page numbers
  start again in each part.

## Background reports
For reports that take too long for one request.

```csharp
builder.Services.AddReportForge().AddPlaywrightPdfConverter().AddBackgroundReportQueue();

// From your own code, with any model or page settings:
ReportJob job = await queue.EnqueueAsync(new ReportJobSubmission("Statement.cshtml") { Model = data }, ct);
await foreach (var update in queue.WatchAsync(job.Id, ct)) { /* Queued, Running, Completed or Failed */ }
await using Stream? pdf = await queue.OpenResultAsync(job.Id, ct);

// Over HTTP, for signed-in users:
app.MapReportQueueEndpoints("/api/reports", (http, request) => ValueTask.FromResult(
    request.Report == "Statements/Monthly.cshtml" && http.User.IsInRole("Finance")
        ? new PdfRenderOptions { Tenant = http.User.FindFirst("tenant")?.Value }
        : null));                                                  // null refuses with 403
```
| Endpoint | Does |
| :--- | :--- |
| `POST enqueue` `{ "report": "...", "model": { } }` | `202` with `jobId`; `429` when a limit is reached |
| `GET jobs/{id}` | Status |
| `GET jobs/{id}/events` | The same as server-sent `status` events until it finishes |
| `GET jobs/{id}/download` | The PDF; `409` until it is ready |
| `DELETE jobs/{id}` | Removes a finished job and its PDF |

**Access**
- Every endpoint needs a signed-in user. A job is visible only to the user who queued it.
- **The caller supplies the report data.** Allow only reports where that is acceptable: someone could otherwise
  produce an official-looking document with figures of their choosing. Where data must come from your system,
  write your own endpoint that loads it and calls `IReportQueue`, setting `Owner`. Note that `Owner` for the
  built-in endpoints is the claim's issuer, a new line, and the user's id.
- Tenant and page settings come from your function, never from the request.
- Add rate limiting if users are not trusted. The limits are per user, not for total disk use.

**Limits and lifetime** (`ReportQueueOptions`)
- **The queue is in memory and for one instance.** Unfinished jobs are lost when the application stops, and a second
  instance does not see them: run one instance, or keep each user on the same one. A job store shared by several
  running instances is not supported: on start-up each instance fails the unfinished jobs it finds that are older than
  itself, which would be the other instances' running jobs. Give each instance its own store.
- JSON posted to `enqueue` is held to the same completeness rules as `...FromJson...` (a missing number fails the job
  instead of printing 0). A job whose state the store keeps refusing is given up on after ten attempts, with one
  error in the log.
- Finished jobs and PDFs are removed after `Retention` (1 hour).
- PDFs are stored in `App_Data/report-jobs`. They contain report data: keep that folder out of source control.
- Half of `MaxConcurrentPdfRenders` is used by default, so direct requests still get through.
- Jobs may print for 5 minutes (`PdfTimeout`); `PdfRenderOptions.Timeout` sets it for one document.
- `IReportBlobStore` and `IReportJobStore` can be replaced (cloud storage, a database). Register yours first.
  No cloud store is included.

## Catalog and changes
```csharp
IReadOnlyList<ReportDescriptor> reports = catalog.GetReports();   // IReportCatalog, always current
await foreach (var change in catalog.WatchAsync(ct)) { /* change.Added, .Modified, .Deleted */ }
```
- Files and folders starting with `_` or `.` are not listed. Linked folders are not searched.
- `{name}.sample.json` beside a template is reported as its sample data.
- The layout shown is the one written in the template; `_ViewStart` and computed layouts are not detected.
- Edits are picked up about a quarter of a second after saving. If file events do not reach the app
  (many Docker bind mounts and network shares), set `UsePollingWatcher = true`.

## Preview studio
```csharp
if (app.Environment.IsDevelopment()) app.MapReportForgeStudio();          // http://.../report-studio
app.MapReportForgeStudio().RequireAuthorization("Admins");                // anywhere else
```
Pick a report, edit its JSON, and watch the preview follow your saves to templates, CSS and data.
Ctrl/Cmd+S writes `{name}.sample.json`. If the file changed on disk since you started editing, nothing is written
until you save a second time or reload it.

**Access.** The studio runs templates with data you type and writes sample files.
- Without a policy it answers only in Development, and only to requests from the same machine. **There is no
  sign-in:** any program or user on that machine can use the studio, render reports with data they choose and write
  sample files (and, with editing on, templates).
  For a container or VM in development, set `StudioAllowRemoteAccess = true`; anyone who can reach the app can then use it.
  Open it by `localhost` or IP address, or list the name in `StudioHostNames`. Other names are refused, because a
  website can point its own name at your machine (DNS rebinding).
- With a policy, use a browser sign-in scheme (cookies, Windows). The page cannot attach bearer tokens.
- Behind a reverse proxy or tunnel, set an authorization policy. Without one, **the studio refuses any request that
  carries proxy headers by design** (`Forwarded`, `Via`, `X-Forwarded-*`, `X-Real-IP`, and `X-Original-*` other than
  `X-Original-For`, which includes what ASP.NET's forwarded headers middleware leaves behind). A caller must not be able
  to vouch for itself, so a local proxy, even a correctly configured one, is refused: reach the studio directly on
  `localhost`. A proxy that adds none of these headers makes every caller look like this machine, and nothing in the
  app can tell. With a policy, also configure forwarded headers so the app sees the public host name.
- Requests from a page on another site are refused, reads as well as writes (`Sec-Fetch-Site` other than
  `same-origin`/`none`, or an `Origin` that is not the studio's own host), even if your application allows any origin
  with CORS. Writes also need the `X-ReportForge` header, which the studio page sends.

**HTML preview vs PDF.** HTML mode imitates the paper, taking its size from the CSS `@page` rule (or the size you
pick). Expect no page breaks, page numbers or scripts. PDF mode is the real output.

### Editing templates
```csharp
builder.Services.AddReportForge(o => o.StudioAllowEditing = builder.Environment.IsDevelopment());
```
> **Warning:** templates are executable C#. With editing on, anyone who can use the studio can run any code on
> that machine with the application's rights. A cross-site scripting flaw elsewhere in your application could
> also drive the editor from a signed-in developer's browser.

- Off by default, and ignored outside the Development environment, even with a policy.
- The same switch lets the studio upload `.xlsx` files (replace an Excel template or add one; see [Excel](#excel)), and, with `AllowWrites`, lets
  the MCP server's Excel tools change templates.
- Edits and creates `.cshtml` and `.css` files; the preview updates when you save (Ctrl/Cmd+S).
- `.razor` component source can be edited too: see [Editing components in the studio](#editing-components-in-the-studio).
- A file changed elsewhere is never overwritten without asking. Every write is logged (user and path), including
  sample data saves.
- Saving keeps a file's byte order mark and its first line ending; a file with mixed line endings is normalised to
  the first one seen. A UTF-16 sample file is read, but saving it writes UTF-8. UTF-32 and other non-UTF-8 files are
  refused, never rewritten.
- Names Windows reserves (`CON`, `PRN`, `AUX`, `NUL`, `COM1`-`COM9`, `LPT1`-`LPT9`, with any extension) and anything
  reached through a symbolic link are refused.
- The studio page keeps one event stream open per browser tab (to follow file changes); each open tab holds a
  connection and a file watcher subscription until it is closed. The bundled editor is revalidated with the browser
  (ETag) rather than cached for a fixed time, so an upgrade takes effect at once.
- There is no server-side undo: keep reports under git. Rename and delete are not available.
- Colouring only; there is no C# autocomplete.
- Each saved version of a template stays in memory until the application restarts.

The editor is [Monaco](https://github.com/microsoft/monaco-editor) (MIT), bundled in the package;
`tools/update-monaco.sh` rebuilds the bundled files.

## Checking reports in CI
```csharp
[Fact]
public async Task All_reports_render()
{
    await using var app = BuildYourApp();      // anything that has called AddReportForge
    (await ReportVerifier.VerifyAsync(app.Services, new() { RenderPdf = true })).EnsureSucceeded();
}
```
Every report is rendered with its `.sample.json`. It fails for a report that does not render, has no sample data
or data that does not fit the model (a missing or misspelt column, including optional ones), or refers to a local file
that is not there, and when no reports are found or none was rendered (reports skipped with `RequireSampleData = false`
are counted apart and are not passes). It cannot tell whether a page *looks*
right, and does not see files named by `srcset` or built by scripts. The demo has `dotnet run -- verify`.

## AI coding assistants
- `dotnet msbuild -t:ReportForgeAddSkill` copies a guide to writing reports into `.claude/skills/reportforge/`
  (`-p:ReportForgeSkillDirectory=...` for another place). Nothing is copied unless you run it.
- `AspNet.Core.ReportForge.Mcp` lets an assistant render and check reports, and (with `AllowWrites`, Development only) read, edit and upload Excel templates; see [its README](src/ReportForge.Mcp/README.md).
  The demo serves it at `/report-mcp`.

## Run
Requires the .NET 10 SDK (see `global.json`). From the repository root:

    dotnet run --project samples/ReportForge.DemoApp -- install-browser
    dotnet test
    dotnet run --project samples/ReportForge.DemoApp   # then open http://localhost:5199/report-studio

CI (GitHub Actions) runs the tests on Windows for every push and pull request. To run Ubuntu, macOS or all three, use
Actions > CI > Run workflow and choose the systems. Only the Ubuntu job runs the SQL Server and Gotenberg tests, the LibreOffice check
and packing.

The demo also has /reports, /invoice.pdf and /ticket.pdf. Its plain HTML routes (`/invoice`) show no styles
or images, because only the studio and the PDF converter serve report assets.

To try sign-in, run the mock OpenID Connect provider and the app that uses it, then open
http://localhost:5399/report-studio (users `alice` / `alice-pw` and `bob` / `bob-pw`). The provider is for local testing only:

    dotnet run --project samples/ReportForge.DemoIdp      # http://localhost:5300
    dotnet run --project samples/ReportForge.OidcDemo     # http://localhost:5399

`samples/ReportForge.DemoApp` signs in with an API key instead (`demo-key-123` in its `appsettings.json`).

To try stored procedures, run `samples/ReportForge.DemoApp/Data/setup.sql` on a SQL Server you can use, then
start the demo with `ConnectionStrings__ReportForge` pointing at the `ReportForgeDemo` database. The
**Sales** report then has **Run SP**, and `/sales-live.pdf?year=2025` reads from the database.

The stored procedure tests are skipped unless `REPORTFORGE_TEST_SQL` names a server;
`docker-compose.sqlserver.yml` starts a throwaway one (instructions inside).

The Gotenberg tests are skipped unless `REPORTFORGE_TEST_GOTENBERG` names a server;
`docker-compose.gotenberg.yml` starts one. To run the demo on it, set `Gotenberg__Url`.

## Linux and containers
Run the tests in a Linux container (the stored procedure and Gotenberg server tests are skipped):

    docker build -f Dockerfile.tests -t reportforge-tests .
    docker run --rm --init --ipc=host reportforge-tests

`Dockerfile.tests` also shows what a deployment image needs: Chromium and its system libraries, installed with
`ReportForgeBrowser.Install(withSystemDependencies: true)` as root, plus the fonts your reports use.

CI (`.github/workflows/ci.yml`) builds and tests on Linux, Windows and macOS.

See [docs/PROJECT_STRUCTURE.md](docs/PROJECT_STRUCTURE.md) for where things are and what is still open.

## Licence
[MIT](LICENSE). Copyright (c) 2026 Nahid Hasan.

The packages bundle the Monaco editor (MIT, notices included). The Excel package depends on ClosedXML (MIT) and its dependencies; their licences are listed in `third-party/ThirdPartyNotices.txt` in that package. The demo includes the Noto Sans Bengali font under
the SIL Open Font License (`samples/ReportForge.DemoApp/Reports/_Fonts/OFL.txt`). Chromium and Gotenberg are
installed or run separately and keep their own licences.
