# ReportForge: ASP.NET Core Razor-to-PDF Report Generator Library Plan

A reusable ASP.NET Core **Razor Class Library (RCL)** that renders user-authored `.cshtml` templates from a configurable directory into high-fidelity PDFs, complete with custom layout support, custom CSS resolution, dynamic/strong JSON model binding, and an embedded live-reloading Preview Studio.

---

## 1. Core Capabilities

* **Directory-Based Report Discovery:** Drop `.cshtml` files into a configurable `Reports/` folder—no C# boilerplate classes required per report.
* **Custom Layouts & Partials:** Full support for Razor `Layout = "..."`, `@section`, and `_*.cshtml` shared layouts/partials per report.
* **Flexible CSS & Asset Resolution:** Supports shared layout styles, per-report `.css` files (`Invoice.css`), inline `<style>`, and automatic `<base href>` / Base64 asset resolution for local images and fonts.
* **Dual Model Binding:** Works seamlessly with both strongly-typed `@model MyDto` declarations and untyped `dynamic` (`ExpandoObject`) JSON payloads.
* **High-Fidelity PDF Conversion:** Powered by headless Chromium (`Microsoft.Playwright`) with full CSS Grid/Flexbox, `@page` size/margin control, and repeating table headers.
* **Embedded JSON Preview Studio (`/report-studio`):** Split-screen web UI with live `FileSystemWatcher` auto-reload (SSE), JSON editor, two-way `*.sample.json` persistence, and instant HTML/PDF switching.

---

## 2. Solution & NuGet Package Structure

```text
ReportForge.sln
├── src/
│   └── ReportForge/                              # Razor Class Library (<Sdk="Microsoft.NET.Sdk.Razor">)
│       ├── Configuration/
│       │   ├── ReportForgeOptions.cs             # Directory path, preview route, Chromium args, PDF defaults
│       │   └── ServiceCollectionExtensions.cs    # services.AddReportForge(...) & app.UseReportForgePreview()
│       ├── Abstractions/
│       │   ├── IReportEngine.cs                  # Public API: RenderHtmlAsync & RenderPdfAsync
│       │   ├── IPdfConverter.cs                  # Pluggable HTML -> PDF engine interface
│       │   └── IReportCatalog.cs                 # Discovers templates & sample JSONs
│       ├── Discovery/
│       │   ├── FileSystemReportCatalog.cs        # Scans Reports/ for *.cshtml (ignores _*.cshtml)
│       │   ├── ReportDescriptor.cs               # Metadata: RelativePath, DisplayName, LayoutPath, SampleJsonPath
│       │   └── ReportFileWatcher.cs              # FileSystemWatcher + SSE channel for live reload
│       ├── Rendering/
│       │   ├── RazorFileRenderer.cs              # IRazorViewEngine.GetView() + synthetic ActionContext
│       │   ├── DynamicJsonModelBinder.cs         # Inspects compiled page ModelType -> ExpandoObject or DTO
│       │   └── AssetInliner.cs                   # Resolves relative CSS/images via <base href> or Base64
│       ├── Pdf/
│       │   ├── PlaywrightPdfConverter.cs         # Singleton IBrowser + SemaphoreSlim throttling + @page options
│       │   └── PlaywrightLifecycleService.cs     # IHostedService for Chromium startup/shutdown
│       ├── Preview/
│       │   ├── ReportPreviewMiddleware.cs        # Routes /report-studio UI & REST endpoints
│       │   ├── PreviewApiHandlers.cs             # GET /reports, POST /render, POST /save-sample, GET /watch
│       │   └── wwwroot/
│       │       └── index.html                    # Single-file embedded Split-Screen Preview Studio
│       └── Templates/
│           └── _DefaultPdfLayout.cshtml          # Optional built-in A4 print layout fallback
└── samples/
    └── ReportForge.DemoApp/                      # Sample ASP.NET Core host app
        ├── Program.cs
        └── Reports/
            ├── _Assets/
            │   ├── print-base.css
            │   └── company-logo.png
            ├── _Layouts/
            │   ├── _A4InvoiceLayout.cshtml
            │   └── _PosReceiptLayout.cshtml
            ├── Invoice/
            │   ├── Invoice.cshtml
            │   ├── Invoice.css
            │   └── Invoice.sample.json
            └── Ticket/
                ├── EventTicket.cshtml
                └── EventTicket.sample.json
```

---

## 3. End-to-End Rendering Pipeline

| Stage | Component | Responsibility |
| :--- | :--- | :--- |
| **1. Discovery** | `FileSystemReportCatalog` | Recursively scans `Reports/` for `*.cshtml`. Excludes `_*` files (layouts/partials). Parses top lines to detect `Layout = "..."` and pairs `{ReportName}.sample.json`. |
| **2. Model Binding** | `DynamicJsonModelBinder` | Inspects the compiled Razor page's `ModelType`. If `@model T` exists, deserializes JSON into `T`. If untyped (`dynamic`), converts JSON recursively into `ExpandoObject` / `List<object>`. |
| **3. Razor Execution** | `RazorFileRenderer` | Creates a synthetic `DefaultHttpContext` + `ActionContext`, resolves the template via `IRazorViewEngine.GetView()`, executes custom `Layout` and `@section` blocks, and writes HTML to a `StringWriter`. |
| **4. Asset & CSS Prep** | `AssetInliner` | Injects `<base href="file:///.../Reports/{SubFolder}/">` (or optionally inlines local `.css` and Base64 fonts/images) so Chromium resolves relative styles and images instantly. |
| **5. PDF Generation** | `PlaywrightPdfConverter` | Acquires a `SemaphoreSlim` slot, opens a fresh `IPage` on the singleton Chromium `IBrowser`, loads HTML (`WaitUntilState.NetworkIdle`), and exports `byte[]` with `PreferCSSPageSize = true`. |

---

## 4. Custom Layouts & Custom CSS Strategy

### A. Authoring Patterns
Users can organize styles and layouts in three ways inside `Reports/`:

1. **Shared Layout CSS (`_Layouts/_A4InvoiceLayout.cshtml`):**
   * Global `@page` rules, typography, and print resets (`print-color-adjust: exact`).
   * Exposes `@await RenderSectionAsync("Styles", required: false)` for per-report overrides.
   * *(Note: Inside `.cshtml` files, escape CSS at-rules as `@@page` and `@@media`.)*
2. **Co-located Report CSS (`Invoice.cshtml` + `Invoice.css`):**
   * Linked inside `@section Styles { <link rel="stylesheet" href="Invoice.css" /> }`.
   * Standard `.css` syntax (no `@@` escaping) with full IDE autocomplete.
3. **Inline `<style>` Blocks:**
   * Direct `<style>` tags inside any `.cshtml` file for quick report-specific adjustments.

### B. Built-in Print CSS Defaults
The library injects a lightweight base print stylesheet ensuring predictable PDF output:
* **Exact Colors:** `* { -webkit-print-color-adjust: exact; print-color-adjust: exact; }`
* **Pagination Control:** `thead { display: table-header-group; }` (repeats table headers on new pages) and `tr, .no-break { break-inside: avoid; }` (prevents rows from splitting across page boundaries).
* **CSS-Driven Page Sizes:** `PreferCSSPageSize = true` allows `_PosReceiptLayout.cshtml` (`@@page { size: 80mm 200mm; }`) and `_A4InvoiceLayout.cshtml` (`@@page { size: A4; }`) to coexist without C# configuration changes.

---

## 5. Host Application Integration (Developer API)

### Registration (`Program.cs`)
```csharp
builder.Services.AddReportForge(options =>
{
    options.ReportsDirectory = "Reports";
    options.DefaultPdfFormat = "A4";
    options.MaxConcurrentPdfRenders = 4;
    options.InlineLocalAssets = false; // Uses <base href> by default; true for Base64 inlining
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseReportForgePreview("/report-studio");
}
```

### Generating PDFs in Production Services
```csharp
public class ReportController(IReportEngine reportEngine) : ControllerBase
{
    [HttpPost("api/reports/invoice")]
    public async Task<IActionResult> GenerateInvoice([FromBody] InvoiceDto model)
    {
        // Accepts either a strongly-typed C# object or a raw JSON string
        byte[] pdf = await reportEngine.RenderPdfAsync("Invoice/Invoice.cshtml", model);
        return File(pdf, "application/pdf", "Invoice.pdf");
    }
}
```

---

## 6. Preview Studio Architecture (`/report-studio`)

Bundled as an embedded static SPA (`wwwroot/index.html`) served via `ManifestEmbeddedFileProvider`:

### Backend Endpoints (`ReportPreviewMiddleware`)
* `GET /report-studio` — Serves the split-screen Preview Studio UI.
* `GET /report-studio/api/reports` — Returns the folder tree of discovered `.cshtml` reports, active layout paths, and `*.sample.json` payloads.
* `POST /report-studio/api/render` — Renders `{ reportPath, jsonPayload, format: "html" | "pdf" }` and returns `text/html` or `application/pdf` (or structured line/column Razor/JSON errors).
* `POST /report-studio/api/save-sample` — Persists edited JSON directly back to `{ReportName}.sample.json` on disk.
* `GET /report-studio/api/watch` — **Server-Sent Events (SSE)** stream driven by `FileSystemWatcher` monitoring `*.cshtml`, `*.css`, and `*.json` inside `Reports/`.

### Frontend Workspace
* **Left Pane:** Searchable folder tree of `.cshtml` files, layout indicator badge, JSON editor with validation, **Format JSON**, and **Save Sample to Disk**.
* **Right Pane:** Instant toggle between **HTML Mode** (simulated paper sheet for rapid CSS tweaking) and **PDF Mode** (exact Chromium PDF output), plus zoom controls and **Download PDF**.

---

## 7. Phased Implementation Roadmap

| Phase | Scope & Deliverables | Acceptance Criteria |
| :--- | :--- | :--- |
| **Phase 1: Core Razor Engine** | Create RCL (`Microsoft.NET.Sdk.Razor` + `Microsoft.AspNetCore.Mvc.Razor.RuntimeCompilation`). Build `RazorFileRenderer` and `DynamicJsonModelBinder`. | Unit tests render `.cshtml` templates using both `@model StrongDto` and `dynamic` (`ExpandoObject`), with custom `Layout` and `@section`. |
| **Phase 2: Directory Catalog & Watcher** | Build `FileSystemReportCatalog` (skipping `_*` files) and `ReportFileWatcher` (250ms debounce). | Dropping a new `.cshtml` into `Reports/` updates the catalog immediately without restarting the host app. |
| **Phase 3: Playwright PDF & CSS Pipeline** | Build `PlaywrightLifecycleService`, `PlaywrightPdfConverter` (`SemaphoreSlim` throttling), and `AssetInliner`. | 20 concurrent PDF renders complete cleanly; local `.css`, images, fonts, and `@page` sizes render accurately. |
| **Phase 4: Preview Studio Middleware & UI** | Build `ReportPreviewMiddleware`, REST + SSE endpoints, and embedded `wwwroot/index.html`. | Saving a `.cshtml` or `.css` file in an IDE auto-refreshes the browser preview within ~1s; saving sample JSON updates disk. |
| **Phase 5: Security & NuGet Packaging** | Enforce path-traversal protection on `ReportsDirectory`, add optional auth policy for preview, and configure `dotnet pack` with embedded manifest. | Clean `.nupkg` installs into a fresh ASP.NET Core project and generates a PDF in under 3 minutes. |

---

## 8. Security & Production Safeguards

1. **Path Traversal Protection:** Resolve `Path.GetFullPath(Path.Combine(reportsRoot, requestedPath))` and verify `.StartsWith(reportsRoot, StringComparison.OrdinalIgnoreCase)` before reading or writing any file.
2. **Preview Environment Guard:** Require explicit opt-in (`app.UseReportForgePreview()`) and support ASP.NET Core authorization policies (`RequireAuthorization("AdminPolicy")`) if enabled outside `Development`.
3. **Graceful Error Formatting:** Catch `CompilationFailedException` (Razor syntax errors) and `JsonException` (malformed sample JSON) and render readable diagnostic overlays in the preview pane.
4. **Container Readiness:** Document `playwright install chromium --with-deps` for Linux Docker images so headless Chromium runs reliably in CI/CD and production servers.