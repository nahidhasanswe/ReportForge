# ReportForge: Modern ASP.NET Core Razor-to-PDF & EF Core Reporting Engine

A modular, cloud-native ASP.NET Core (`.NET 10+`) reporting ecosystem that transforms `.cshtml` folder templates and compiled `.razor` components into high-fidelity PDFs, paired with an Entity Framework Core stored procedure execution library, pluggable PDF engines (in-process Playwright or Gotenberg sidecar), async background queuing, and an embedded live-reloading Preview Studio.

---

## 1. Ecosystem & NuGet Package Architecture

The solution is decoupled into focused, trim-safe NuGet packages so applications only pull in the dependencies they need:

```text
ReportForge.sln
├── src/
│   ├── ReportForge.Abstractions/                 # 100% Native AOT & Trim-Safe Contracts
│   │   ├── IReportEngine.cs                      # RenderHtmlAsync, RenderPdfAsync, RenderPdfToStreamAsync, RenderMergedPdfAsync
│   │   ├── IPdfConverter.cs                      # Pluggable HTML -> PDF engine (Playwright / Gotenberg)
│   │   ├── IReportRenderer.cs                    # Strategy: RazorFileRenderer (.cshtml) & RazorComponentRenderer (.razor)
│   │   ├── IReportBlobStore.cs                   # Storage abstraction for background jobs (Local, S3, Azure Blob)
│   │   └── Serialization/
│   │       └── ReportForgeJsonContext.cs         # System.Text.Json source-generated context (zero reflection)
│   │
│   ├── ReportForge/                              # Core Rendering, Discovery, Streaming & Preview Studio
│   │   ├── Configuration/
│   │   │   ├── ReportForgeOptions.cs             # Directory path, preview route, concurrency limits, watermarks
│   │   │   └── ServiceCollectionExtensions.cs    # services.AddReportForge(...) & app.UseReportForgePreview()
│   │   ├── Discovery/
│   │   │   ├── FileSystemReportCatalog.cs        # Scans Reports/ for *.cshtml (ignores _*.cshtml)
│   │   │   ├── TenantTemplateResolver.cs         # Resolves _Tenants/{tenantKey}/... with fallback
│   │   │   └── ReportFileWatcher.cs              # Debounced FileSystemWatcher + SSE live reload
│   │   ├── Rendering/
│   │   │   ├── RazorFileRenderer.cs              # IRazorViewEngine.GetView() for runtime .cshtml files
│   │   │   ├── RazorComponentRenderer.cs         # Blazor HtmlRenderer for zero-MVC compiled .razor components
│   │   │   ├── DynamicJsonModelBinder.cs         # Binds JSON -> @model StrongDto OR dynamic ExpandoObject
│   │   │   ├── AssetInliner.cs                   # <base href>, Base64 CSS/fonts/images, watermarks
│   │   │   └── ReportRazorHelper.cs              # @Report helper (Base64 images, SVG QR codes, page numbers)
│   │   ├── Background/
│   │   │   ├── ReportJobChannel.cs               # Bounded System.Threading.Channels queue
│   │   │   ├── ReportBackgroundWorker.cs         # BackgroundService draining jobs + SSE/SignalR status push
│   │   │   └── ReportQueueEndpoints.cs           # POST /enqueue (202 Accepted) & GET /jobs/{id}
│   │   ├── Preview/
│   │   │   ├── ReportPreviewMiddleware.cs        # Routes /report-studio UI, REST, SSE & MCP dev endpoints
│   │   │   ├── ISpPreviewHandler.cs              # Extension hook implemented by ReportForge.EntityFrameworkCore
│   │   │   └── wwwroot/
│   │   │       └── index.html                    # Single-file embedded Split-Screen Preview Studio
│   │   ├── contentFiles/any/any/
│   │   │   └── SKILL.md                          # Bundled AI-assistant guide for scaffolding valid reports
│   │   └── Testing/
│   │       └── ReportVerifier.cs                 # CI/CD helper to validate all .cshtml + .sample.json pairs
│   │
│   ├── ReportForge.Playwright/                   # In-Process Headless Chromium PDF Provider
│   │   ├── PlaywrightPdfConverter.cs             # Warm IBrowser + IPage pool + Stream/byte[] output
│   │   └── PlaywrightLifecycleService.cs         # IHostedService managing Chromium lifecycle
│   │
│   ├── ReportForge.Gotenberg/                    # Cloud-Native Docker Sidecar PDF Provider
│   │   └── GotenbergPdfConverter.cs              # MultipartFormDataContent HTTP client + PDF/A-4 support
│   │
│   └── ReportForge.EntityFrameworkCore/          # Companion EF Core Stored Procedure Library
│       ├── Abstractions/
│       │   └── IStoredProcedureExecutor.cs       # ExecuteAsync (single/multi-set), ExecuteJsonAsync
│       ├── Execution/
│       │   ├── EfStoredProcedureExecutor.cs      # Uses DbContext connection & active transaction
│       │   ├── DbDataReaderMapper.cs             # Normalizes plain rows & multi-tables (Single vs List)
│       │   ├── JsonParameterConverter.cs         # Converts JSON preview parameters -> CLR types
│       │   └── SpSchemaInspector.cs              # Queries sys.parameters to auto-scaffold *.sp.json
│       └── Extensions/
│           ├── ReportEngineSpExtensions.cs       # RenderPdfFromSpAsync & PreviewFromSpAsync
│           └── EfCoreServiceCollectionExtensions.cs
│
└── samples/
    └── ReportForge.DemoApp/                      # Reference .NET 10 Host Application
        ├── Program.cs
        ├── Components/
        │   └── MonthlySummaryReport.razor        # Example strongly-typed .razor report component
        └── Reports/
            ├── _ViewImports.cshtml               # Injects @inject ReportRazorHelper Report
            ├── _Assets/
            │   ├── print-base.css
            │   └── company-logo.png
            ├── _Fonts/
            │   └── NotoSansBengali-Regular.woff2
            ├── _Layouts/
            │   ├── _A4InvoiceLayout.cshtml
            │   └── _PosReceiptLayout.cshtml
            ├── _Tenants/
            │   └── acme/
            │       └── Invoice/
            │           └── Invoice.cshtml        # Tenant-specific template override
            └── Invoice/
                ├── Invoice.cshtml
                ├── Invoice.css
                ├── Invoice.sample.json
                └── Invoice.sp.json
```

---

## 2. Dual Rendering Engine (`.cshtml` Runtime + `.razor` Component)

`IReportEngine` routes requests to the appropriate `IReportRenderer` implementation automatically:

1. **Directory `.cshtml` Templates (`RazorFileRenderer`):**
   * Best for runtime-editable business templates dropped into `Reports/` without recompiling the app.
   * Supports custom `Layout = "..."`, `@section`, co-located `.css`, tenant overrides (`_Tenants/{tenantKey}/...`), and both `@model StrongDto` and `dynamic` (`ExpandoObject`) binding.
2. **Compiled `.razor` Components (`RazorComponentRenderer`):**
   * Uses `Microsoft.AspNetCore.Components.Web.HtmlRenderer` to render strongly-typed Blazor components (`RenderComponentAsync<InvoiceComponent>(parameters)`) directly to HTML without spinning up `HttpContext` or MVC `IRazorViewEngine`.
   * Enables reusable, compile-time-checked subcomponents (`<InvoiceTable />`, `<QrBadge />`) and Native AOT compatibility when paired with source-generated JSON models.

---

## 3. Pluggable PDF Providers & Zero-Allocation Streaming

### A. Choose Your PDF Execution Backend
| Provider Package | Deployment Model | Best For |
| :--- | :--- | :--- |
| **`ReportForge.Playwright`** | In-process singleton `IBrowser` + pooled `IPage` instances | Single-server deployments, VMs, or apps wanting zero external containers. |
| **`ReportForge.Gotenberg`** | Lightweight Docker sidecar container over HTTP (`MultipartFormDataContent`) | Kubernetes / containerized microservices needing isolated Chromium RAM and native PDF/A-4 archival output. |

### B. Memory-Safe Streaming (`RenderPdfToStreamAsync`)
Instead of allocating massive `byte[]` buffers on the Large Object Heap (LOH) for 200-page statements or batch exports, stream PDF bytes directly to the HTTP response:

```csharp
app.MapGet("/api/invoices/{id:int}/stream", (
    int id,
    IReportEngine reports,
    IServiceProvider sp,
    CancellationToken ct) =>
{
    return Results.Stream(async outputStream =>
    {
        await reports.RenderPdfFromSpToStreamAsync(
            sp,
            reportPath: "Invoice/Invoice.cshtml",
            destination: outputStream,
            parameters: new { InvoiceId = id },
            ct: ct);
    }, contentType: "application/pdf", fileDownloadName: $"Invoice-{id}.pdf");
});
```

---

## 4. EF Core Stored Procedure Integration (`ReportForge.EntityFrameworkCore`)

### Convention-Based SP Sidecar (`Reports/Invoice/Invoice.sp.json`)
```json
{
  "storedProcedure": "dbo.usp_GetInvoiceReport",
  "parameters": {
    "InvoiceId": 1042
  },
  "resultSets": [
    { "name": "Header", "singleRow": true },
    { "name": "Items", "singleRow": false }
  ]
}
```

### Key Capabilities
* **Plain Rows & Multi-Table Normalization (`DbDataReaderMapper`):**
  * Single result set with no explicit config maps to `Model.Rows` and `Model.RowCount`.
  * Multi-result-set SPs map via `ResultSet.Single("Header")` (object or `null`) and `ResultSet.List("Items")` (always a `List<ExpandoObject>`, even if 0 or 1 row is returned, preventing `@foreach` crashes).
  * Automatically converts `DBNull.Value` to `null` and deduplicates colliding column names (`Id`, `Id_1`).
* **Transaction Sharing:** Reuses `DbContext.Database.GetDbConnection()` and attaches `CurrentTransaction` without disrupting EF Core's connection lifecycle.
* **Auto-Scaffolding (`SpSchemaInspector`):** Queries SQL Server `sys.parameters` from `/report-studio` to auto-generate `*.sp.json` skeletons.

---

## 5. Async Background Queue (`Channel<T>`) for Heavy Reports

For large batch PDFs or complex reports that exceed standard HTTP timeout windows:

1. **Enqueue (`POST /api/reports/enqueue`):** Writes a `ReportJob` into a bounded `Channel<ReportJob>` and returns `202 Accepted` with `{ "jobId": "..." }`.
2. **Worker (`ReportBackgroundWorker`):** Drains jobs respecting `MaxConcurrentPdfRenders`, streams the generated PDF to `IReportBlobStore` (local disk, S3, or Azure Blob), and notifies the client via **SSE** or **SignalR**.
3. **Download (`GET /api/reports/jobs/{jobId}/download`):** Streams the completed PDF from `IReportBlobStore`.

---

## 6. Custom CSS, Assets & `@Report` Razor Helpers

* **Asset & Font Resolution (`AssetInliner`):**
  * Injects `<base href="file:///.../Reports/{SubFolder}/">` (or Base64-inlines local `.css`, `.woff2` fonts, and images when `InlineLocalAssets = true`).
  * Awaits `document.fonts.ready` before PDF capture so custom fonts and complex scripts (Bangla, Arabic, CJK) shape accurately in Linux containers.
  * Injects print defaults (`print-color-adjust: exact`, `thead { display: table-header-group; }`, `tr { break-inside: avoid; }`) and optional diagonal watermarks (`DRAFT`, `VOID`, `PAID`).
* **Built-in `@Report` Helper (via `_ViewImports.cshtml`):**
  * `@Report.ImageBase64("_Assets/logo.png")`
  * `@Report.QrCode(Model.Header.VerifyUrl, size: 110)` — Inline SVG QR code generator.
  * `@Report.PageNumber()` / `@Report.TotalPages()` — Running header/footer counters.

---

## 7. Preview Studio (`/report-studio`) & AI Tooling

* **Split-Screen Designer Workspace:**
  * Live `FileSystemWatcher` + SSE auto-reloads the preview pane within ~1s whenever `.cshtml`, `.css`, or `.json` files are saved.
  * Toggle between **Fast HTML** (simulated paper sheet) and **Exact PDF**, switch **Tenant Overrides**, edit JSON, click **Save Sample to Disk**, or click **Run SP** (executing server-side allowlisted `*.sp.json` procedures).
* **AI Coding Assistant Support (`SKILL.md` & Dev MCP):**
  * Ships `SKILL.md` inside NuGet `contentFiles` so AI assistants (Cursor, Claude Code, Rider AI, Copilot) automatically understand the folder conventions, `@@page` escaping rules, and `@Report` helpers.
  * Exposes an optional Development MCP endpoint so AI agents can render a template with sample JSON, inspect page breaks, and iterate on CSS automatically.

---

## 8. Host Application Setup (`Program.cs`)

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<AppDbContext>(opt =>
    opt.UseSqlServer(builder.Configuration.GetConnectionString("Default")));

// 1. Core ReportForge engine (.cshtml + .razor + Background Queue)
builder.Services.AddReportForge(options =>
{
    options.ReportsDirectory = "Reports";
    options.DefaultPdfFormat = "A4";
    options.MaxConcurrentPdfRenders = 4;
    options.ReloadMode = builder.Environment.IsDevelopment()
        ? TemplateReloadMode.Watch
        : TemplateReloadMode.OnDemand;
})
.AddPlaywrightPdfConverter()       // Or .AddGotenbergPdfConverter("http://gotenberg:3000")
.AddBackgroundReportQueue();       // Enables Channel<T> async job queue

// 2. Companion EF Core Stored Procedure support
builder.Services.AddReportForgeEfCore<AppDbContext>(
    allowSpExecutionInPreview: builder.Environment.IsDevelopment());

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseReportForgePreview("/report-studio");
}

app.MapReportQueueEndpoints("/api/reports");
app.Run();
```

---

## 9. Phased Implementation Roadmap

| Phase | Scope & Deliverables | Acceptance Criteria |
| :--- | :--- | :--- |
| **Phase 1: Abstractions & Dual Renderers** | `ReportForge.Abstractions` (source-generated JSON), `RazorFileRenderer` (`.cshtml`), `RazorComponentRenderer` (`.razor`), `TenantTemplateResolver`. | Unit tests render both runtime `.cshtml` (strong + `dynamic`) and compiled `.razor` components with custom layouts. |
| **Phase 2: Assets, Helpers & Catalog** | `FileSystemReportCatalog`, debounced `ReportFileWatcher`, `AssetInliner` (`<base href>`, Base64, fonts, watermarks), and `@Report` helper (QR codes, page numbers). | Custom CSS, `.woff2` fonts, SVG QR codes, and tenant overrides render cleanly; file watcher detects new templates live. |
| **Phase 3: Pluggable PDF & Streaming** | `ReportForge.Playwright` (pooled `IPage`), `ReportForge.Gotenberg` (sidecar HTTP client), `RenderPdfToStreamAsync`, and `RenderMergedPdfAsync`. | Zero-LOH streaming works on 200-page PDFs; swapping between Playwright and Gotenberg requires only a 1-line DI change. |
| **Phase 4: EF Core SP Companion** | `EfStoredProcedureExecutor`, `DbDataReaderMapper` (plain rows & multi-set `Single`/`List`), `SpSchemaInspector`, and `RenderPdfFromSpAsync`. | Single and multi-result-set SQL Server SPs stream directly to PDF in one extension call. |
| **Phase 5: Preview Studio, Queue & CI** | `ReportPreviewMiddleware` (SSE, JSON + Run SP + Save Sample), `Channel<T>` background queue, `ReportVerifier` xUnit helper, and `SKILL.md`. | Saving `.cshtml`/`.css` refreshes browser PDF within ~1s; CI test validates all sample reports; NuGet packs cleanly. |