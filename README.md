# ReportForge

Renders Razor report templates from a folder. Renders to HTML and to PDF (headless Chromium). Lists reports and watches them for changes. The preview studio is not built yet.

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

## Run
    dotnet run --project samples/ReportForge.DemoApp -- install-browser
    dotnet test
    dotnet run --project samples/ReportForge.DemoApp   # then open /reports, /invoice.pdf or /ticket.pdf

The HTML routes (`/invoice`) show no styles or images yet; the preview studio will serve those.

See `ReportForge_Solution_Plan.md` for the roadmap.
