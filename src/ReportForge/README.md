<p align="center">
  <img src="https://raw.githubusercontent.com/nahidhasanswe/ReportForge/develop/assets/logo/logo-mark-512.png" alt="ReportForge" width="96">
</p>

# AspNet.Core.ReportForge

> **Beta.** `0.1.0-beta.1` is a pre-release: the API can still change before 1.0. Install with `--prerelease`, for example
> `dotnet add package AspNet.Core.ReportForge --prerelease`.

Renders Razor reports to HTML and PDF in ASP.NET Core: `.cshtml` templates dropped into a folder, or compiled
`.razor` components. Includes a report catalog, a live preview studio, background rendering and a checker for CI.

**Templates are executable C#. Only trusted developers may write to the reports folder.**

## Install
Requires .NET 10 and an ASP.NET Core application (`Microsoft.NET.Sdk.Web`).

    dotnet add package AspNet.Core.ReportForge.Playwright     # includes AspNet.Core.ReportForge; or AspNet.Core.ReportForge.Gotenberg

## Your first report
**1. Register** (`Program.cs`):
```csharp
using AspNet.Core.ReportForge;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddReportForge(o => o.ReportsDirectory = "Reports")
    .AddPlaywrightPdfConverter();
var app = builder.Build();

if (app.Environment.IsDevelopment()) app.MapReportForgeStudio();   // /report-studio

app.MapGet("/hello.pdf", async (IReportEngine reports, CancellationToken ct) =>
    Results.File(await reports.RenderPdfAsync("Hello/Hello.cshtml", new { Name = "World" }, cancellationToken: ct),
        "application/pdf"));
app.Run();
```
**2. Install Chromium** once per machine: call `ReportForgeBrowser.Install()`.

**3. Add the report** in the project folder:

`Reports/Hello/Hello.cshtml`
```cshtml
<!DOCTYPE html>
<html>
<head><meta charset="utf-8"><link rel="stylesheet" href="Hello.css"></head>
<body><h1>Hello @Model.Name</h1></body>
</html>
```
`Reports/Hello/Hello.css`
```css
@page { size: A4; margin: 15mm; }
```
`Reports/Hello/Hello.sample.json`
```json
{ "Name": "World" }
```
**4. Run** and open `/hello.pdf`, or `/report-studio` to edit with a live preview.

The package's build targets keep `Reports/` out of the host's Razor build and copy it to the output (`.razor` files there compile as usual). For another
folder name, set `<ReportForgeReportsFolder>` in the project file as well as `ReportsDirectory`.

## The reports folder
```text
Reports/
  _ViewImports.cshtml          shared @using and @inject
  _Layouts/  _Partials/        shared layouts and partials
  _Assets/   _Fonts/           shared images, CSS, fonts
  _Tenants/{key}/...           per-tenant replacements
  Invoice/Invoice.cshtml       a report
  Invoice/Invoice.css          its styles
  Invoice/Invoice.sample.json  its sample data
```
Names starting with `_` or `.` are not listed as reports.

## Writing templates
- With `@model T` the template gets a `T`. Without it, `Model` is dynamic and **case-sensitive**.
- JSON dates are text in dynamic templates. Use a typed model to format them. Numbers in dynamic JSON are always
  `decimal` (`7 / 2` is `3.5`); one that does not fit is an error.
- JSON for a typed model must be complete: a missing or misspelt number, date or constructor value is an error rather than
  a 0 (see `RenderOptions.JsonBinding`; the studio is lenient, `ReportVerifier` also rejects unknown members). A `DateTime`
  keeps the clock time as written; prefer `DateTimeOffset`. A struct with nothing settable cannot be filled and is an error.
  Details are in the main README under Templates.
- A tenant's replacement template inherits the `_ViewImports` and `_ViewStart` of the shared folder it replaces from.
- Inside `.cshtml`, write `@@page`, `@@media` and `@@font-face`.
- Reference files relative to the report (`Invoice.css`) or from the reports root (`/_Assets/logo.svg`).
- Name layouts and partials (`Layout = "_Frame";`) so that tenants can replace them.
- A report cannot use the application's own `Views/Shared` partials by name.

## Rendering
```csharp
string html  = await reports.RenderHtmlAsync("Invoice/Invoice.cshtml", model);
byte[] pdf   = await reports.RenderPdfAsync("Invoice/Invoice.cshtml", model);
byte[] same  = await reports.RenderPdfFromJsonAsync("Invoice/Invoice.cshtml", json);
await reports.RenderPdfToStreamAsync("Invoice/Invoice.cshtml", destination, model);
byte[] bundle = await reports.RenderMergedPdfAsync(
    [new ReportPart("Invoice/Invoice.cshtml", model), new ReportPart("Terms.cshtml")]);
```
- Page size and margins in CSS `@page` win over `PdfRenderOptions`.
- Page numbers: CSS counters, or `PdfPageFields.PageNumber` in `HeaderHtml` / `FooterHtml`.
- Streaming avoids holding the finished PDF in memory; the HTML and assets still pass through it.
- Merged documents number pages per part and are built in memory.

## Tenants, watermarks, helpers
```csharp
var options = new PdfRenderOptions { Tenant = tenantKey, Watermark = "DRAFT" };
```
Files in `Reports/_Tenants/{key}/` replace shared files with the same path. **Take the tenant from the signed-in
user, never from the request.** A watermark is a visual mark, not protection.

With `@inject AspNet.Core.ReportForge.ReportRazorHelper Report`: `@Report.QrCode(Model.Url)` and
`<img src="@Report.ImageBase64("_Assets/logo.png")">`. `InlineLocalAssets` makes self-contained HTML, for email.

## Razor components
```csharp
builder.Services.AddReportForge()
    .AddRazorReport<MonthlySummary>("Monthly/Summary.razor");
```
The model arrives in a `[Parameter]` named `Model`. Stylesheets and `Summary.sample.json` go in
`Reports/Monthly/`; scoped `.razor.css` files are not applied. In components use `Report.QrCodeMarkup`.

To edit `.razor` files in the studio, also name their source folder, and run the app with `dotnet watch`:
```csharp
builder.Services.AddReportForge(o =>
{
    o.StudioAllowEditing = builder.Environment.IsDevelopment();
    o.StudioComponentsDirectory = "Components";
});
```
Components are compiled, so a save shows in the preview only after `dotnet watch` applies it (set
`DOTNET_WATCH_RESTART_ON_RUDE_EDIT=true` so that it never stops to ask) or after you restart the app. Compile
errors appear in that terminal, not in the editor.

## Preview studio
```csharp
if (app.Environment.IsDevelopment()) app.MapReportForgeStudio();
// elsewhere only with a policy and a cookie or Windows sign-in:
// app.MapReportForgeStudio().RequireAuthorization("Admins");
```
Without a policy it answers only in Development and only to this machine (`StudioAllowRemoteAccess`, with `StudioHostNames` for any host name, opens it to
others, for containers). `StudioAllowEditing` adds a template editor (and `.xlsx` upload, with the Excel package), in Development only. **Anyone who can edit
templates can run code on the server.**

**There is no sign-in:** any program or user on the machine can use the studio. Saving sample data does not overwrite
a change made on disk without asking; every write is logged with the user and path. A UTF-16 sample is saved as UTF-8,
and mixed line endings are normalised to the first one seen. Pages of other sites cannot read or write it, even if
your application allows any origin with CORS.

Behind a reverse proxy or tunnel, use an authorization policy. Without one the studio refuses, by design, any request
with proxy headers (`X-Forwarded-*`, `Forwarded`, `Via`, `X-Real-IP`, `X-Original-*` except `X-Original-For`), even
from a correctly configured local proxy: reach it directly on `localhost`. A proxy that adds no such header makes
remote callers look local, and cannot be noticed.

## Background reports
```csharp
builder.Services.AddReportForge().AddPlaywrightPdfConverter().AddBackgroundReportQueue();

var job = await queue.EnqueueAsync(new ReportJobSubmission("Statement.cshtml") { Model = model });
await foreach (var update in queue.WatchAsync(job.Id)) { }
await using var result = await queue.OpenResultAsync(job.Id);

// For signed-in users over HTTP. Your function decides who may queue what.
app.MapReportQueueEndpoints("/api/reports", (http, request) => ValueTask.FromResult(
    request.Report == "Statement.cshtml" ? new PdfRenderOptions() : null));
```
Endpoints: `POST enqueue`, `GET jobs/{id}`, `GET jobs/{id}/events`, `GET jobs/{id}/download`, `DELETE jobs/{id}`.

### Durable mode (database-backed queue, no job lost on restart)

Register the EF Core job store **before** `AddBackgroundReportQueue`:

```csharp
builder.Services.AddReportForgeDbContext<DemoDb>(opts =>
    opts.UseSqlServer("Server=localhost;Database=ReportForge;Trusted_Connection=True"))
    .AddReportForgeEfCoreJobStore<DemoDb>(durable: true);
builder.Services.AddReportForge().AddPlaywrightPdfConverter().AddBackgroundReportQueue();
```

With `Durable = true`:
- Job submissions are persisted to the `ReportJobs` / `ReportJobPayloads` tables in SQL Server (or any EF Core database).
- Unfinished jobs survive process restart, crash (`kill -9`), and clean shutdown.
- After a clean `Ctrl+C` shutdown, in-flight jobs release their lease without attempt penalty and re-run immediately after restart.
- After a crash (`kill -9`), the lease expires and jobs are automatically reclaimed up to 5 attempts (`MaxAttempts`), then marked `Failed` with the error preserved.
- If the process crashed after writing the PDF file, `GetLengthAsync` checks whether the file already exists on disk; if it does, the job is marked `Completed` from the existing file instead of re-rendering.
- Typed `.NET` models are serialized to JSON at enqueue time; unserializable models are rejected immediately with a clear error, not silently at render time.
- The `ReportJobPayloads` table stores the raw JSON + `PdfRenderOptions`, and is deleted when the job finishes (freeing storage).

Blob storage must be durable and shared across instances — the default `FileReportBlobStore` under `App_Data` works for a single instance. For multi-instance deployments, use S3, Azure Blob, or a shared file system.

**Order matters**: `AddReportForgeEfCoreJobStore<TContext>()` must be called before `AddBackgroundReportQueue()`, otherwise the in-memory store is used and jobs are still lost on restart.

| Setting | Default | Meaning |
| :--- | :--- | :--- |
| `Durable` | `false` | Enable database-backed queue; existing behavior unchanged |
| `LeaseDuration` | `2 min` | How long a worker holds a lease before it expires |
| `PollInterval` | `2 s` | How often workers poll for new jobs |
| `MaxAttempts` | `3` (Phase 1) / `5` (Phase 2) | Max retries before a job is Failed |

## Limitations

Native AOT is not supported (rendering uses MVC). Folder templates use Razor runtime compilation, which .NET 10 marks obsolete. Each edited template version stays in memory until restart.

## Third-party content

The studio's editor is Monaco (MIT); its notices are under `third-party/monaco-editor/` in the package.

## Licence

MIT. Copyright (c) 2026 Nahid Hasan.

## Checking reports in CI
```csharp
(await ReportVerifier.VerifyAsync(app.Services, new() { RenderPdf = true })).EnsureSucceeded();
```
(`using AspNet.Core.ReportForge.Testing;`) It fails on render errors, missing sample data or local files, files of a type reports cannot load, and when no reports
are found or none was rendered (reports skipped with `RequireSampleData = false` are counted apart and are not passes). It does not judge how a page looks.

## AI coding assistants
`dotnet msbuild -t:ReportForgeAddSkill` copies a report-writing guide to `.claude/skills/reportforge/`.
See also `AspNet.Core.ReportForge.Mcp`.

## Settings (`ReportForgeOptions`)

| Setting | Default | Meaning |
| :--- | :--- | :--- |
| `ReportsDirectory` | `Reports` | Relative to the content root |
| `ReloadMode` | `Watch` | `OnDemand` stops background watching |
| `UsePollingWatcher` | `false` | For Docker bind mounts and network shares |
| `DefaultPdfFormat` | `A4` | When neither CSS nor the call says |
| `MaxConcurrentPdfRenders` | `4` | Further requests wait |
| `PdfTimeout` | 30s | Per document |
| `InjectPrintStyles` | `true` | Repeating table headers, unsplit rows, exact colours |
| `AllowedHosts` | empty | Other sites a PDF may load from |
| `Watermark` | none | Applied to every render |
| `InlineLocalAssets` | `false` | Self-contained HTML |
| `StudioAllowRemoteAccess`, `StudioAllowEditing` | `false` | See Preview studio |
| `StudioHostNames` | empty | Names accepted with remote access, besides `localhost` and IP addresses |
| `StudioComponentsDirectory` | none | `.razor` source folder the editor may change |

## Troubleshooting

| Problem | Check |
| :--- | :--- |
| "No PDF converter is registered" | Add `.AddPlaywrightPdfConverter()` or the Gotenberg one |
| "Chromium is not installed" | Call `ReportForgeBrowser.Install()` |
| HTML has no styles in your own page | Set `InlineLocalAssets`; only the studio and converters serve report files |
| Changes are not picked up | Set `UsePollingWatcher = true` |
| A `.razor` file cannot be edited in the studio | Set `StudioAllowEditing` and `StudioComponentsDirectory` |
| A saved component does not change the preview | Run with `dotnet watch`, and look there for compile errors |

## Limitations
Native AOT is not supported (rendering uses MVC). Folder templates use Razor runtime compilation, which .NET 10
marks obsolete. Each edited template version stays in memory until restart.

## Third-party content
The studio's editor is Monaco (MIT); its notices are under `third-party/monaco-editor/` in the package.

## Licence
MIT. Copyright (c) 2026 Nahid Hasan.
