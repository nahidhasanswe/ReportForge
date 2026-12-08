# ReportForge

Renders Razor report templates from a folder. Renders to HTML and to PDF (headless Chromium). Includes a live preview studio.

```csharp
builder.Services.AddReportForge(o => o.ReportsDirectory = "Reports");

string html = await engine.RenderHtmlAsync("Invoice/Invoice.cshtml", model);
byte[] pdf  = await engine.RenderPdfAsync("Invoice/Invoice.cshtml", model);
byte[] same = await engine.RenderPdfFromJsonAsync("Invoice/Invoice.cshtml", json);
```

Chromium must be installed once per machine: call `ReportForgeBrowser.Install()`
(on Linux, `Install(withSystemDependencies: true)` as root).

**Templates are executable C#. Only trusted developers may write to the reports directory.**

## Templates
- A template with `@model T` gets a `T`; without it, `Model` is dynamic.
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
Ctrl/Cmd+S writes `{name}.sample.json`.

**Access.** The studio runs templates with data you type and writes sample files.
- Without a policy it answers only in Development, and only to requests from the same machine.
  For a container or VM in development, set `StudioAllowRemoteAccess = true`; anyone who can reach the app can then use it.
- With a policy, use a browser sign-in scheme (cookies, Windows). The page cannot attach bearer tokens.
- Behind a reverse proxy, configure forwarded headers so the app sees the public host name, or saving and rendering are rejected as cross-site.

**HTML preview vs PDF.** HTML mode imitates the paper: pick the size yourself, and expect no page breaks,
page numbers or scripts. PDF mode is the real output.

## Run
    dotnet run --project samples/ReportForge.DemoApp -- install-browser
    dotnet test
    dotnet run --project samples/ReportForge.DemoApp   # then open http://localhost:5199/report-studio

The demo also has /reports, /invoice.pdf and /ticket.pdf. Its plain HTML routes (`/invoice`) show no styles
or images, because only the studio and the PDF converter serve report assets.

See `ReportForge_Solution_Plan.md` for the roadmap.
