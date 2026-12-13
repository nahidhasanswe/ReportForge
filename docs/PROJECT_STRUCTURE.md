# ReportForge Project Structure

ReportForge renders Razor reports to HTML and PDF in ASP.NET Core. How to **use** it is in the
[main README](../README.md) and the README of each package. This document says where things are.

## Repository

```text
ReportForge/
├── src/                      the eight packages
├── tests/                    seven test projects, and `ReportForge.DurableCrashHost`, an application the crash tests start and kill
├── samples/ReportForge.DemoApp/
├── docs/                     this document
├── tools/pack.sh             builds all packages into artifacts/
├── tools/update-monaco.sh    rebuilds the bundled code editor
├── .github/workflows/ci.yml  build and test: Windows on every push and pull request; Linux, macOS or all three from Actions > CI > Run workflow
├── Dockerfile.tests          runs the tests on Linux
├── docker-compose.sqlserver.yml   SQL Server for stored procedure tests
├── docker-compose.gotenberg.yml   Gotenberg for its tests
├── Directory.Build.props     settings shared by all projects: version of C#, warnings, package details
├── global.json               pinned .NET SDK
├── ReportForge.sln
├── LICENSE                   MIT
└── README.md
```

## Packages

```text
AspNet.Core.ReportForge.Playwright ───────────┐
AspNet.Core.ReportForge.Gotenberg ────────────┤
AspNet.Core.ReportForge.EntityFrameworkCore ──┼──► AspNet.Core.ReportForge ──► AspNet.Core.ReportForge.Abstractions
AspNet.Core.ReportForge.Mcp ──────────────────┤
AspNet.Core.ReportForge.Excel ────────────────┘
AspNet.Core.ReportForge.Authentication ───────────► AspNet.Core.ReportForge.Abstractions
```

Package IDs, DLL names and namespaces start with `AspNet.Core.ReportForge`. Project folders, project files and the
solution keep the shorter `ReportForge` names.

| Package | Purpose | Main third-party dependency |
| :--- | :--- | :--- |
| [`AspNet.Core.ReportForge.Abstractions`](../src/ReportForge.Abstractions/README.md) | Contracts and options | none beyond Microsoft.Extensions |
| [`AspNet.Core.ReportForge`](../src/ReportForge/README.md) | Rendering, catalog, preview studio, queue, report checker | Razor runtime compilation, PdfPig, QRCoder |
| [`AspNet.Core.ReportForge.Playwright`](../src/ReportForge.Playwright/README.md) | PDF with in-process Chromium | Microsoft.Playwright |
| [`AspNet.Core.ReportForge.Gotenberg`](../src/ReportForge.Gotenberg/README.md) | PDF through a Gotenberg server | none |
| [`AspNet.Core.ReportForge.EntityFrameworkCore`](../src/ReportForge.EntityFrameworkCore/README.md) | Reports from stored procedures | EF Core (relational) |
| [`AspNet.Core.ReportForge.Excel`](../src/ReportForge.Excel/README.md) | Excel reports from `.xlsx` templates, large exports, studio and CI support | ClosedXML (and through it the Open XML SDK) |
| [`AspNet.Core.ReportForge.Mcp`](../src/ReportForge.Mcp/README.md) | Development-only tools for AI assistants | ModelContextProtocol.AspNetCore |
| [`AspNet.Core.ReportForge.Authentication`](../src/ReportForge.Authentication/README.md) | Sign-in schemes (API key, Basic, JWT, OIDC, studio session) and policies for the studio, queue, MCP and admin surfaces | Microsoft.AspNetCore.Authentication.JwtBearer, .OpenIdConnect |

## `src/ReportForge.Abstractions`

| File | Contents |
| :--- | :--- |
| `IReportEngine.cs` | Render a report to HTML or PDF |
| `IReportRenderer.cs` | A way of producing HTML (`.cshtml`, `.razor`) |
| `IPdfConverter.cs` | Turns HTML into a PDF |
| `IReportCatalog.cs` | The list of reports and their changes |
| `IReportAssetProvider.cs` | Files a report may load |
| `IReportForgeBuilder.cs` | What add-on packages extend |
| `ReportForgeOptions.cs` | All settings |
| `RenderOptions.cs`, `PdfRenderOptions.cs` | Settings for one render |
| `PdfPageFields.cs` | Page number placeholders for headers and footers |
| `ReportPart.cs` | One report inside a merged PDF |
| `ReportQueue.cs` | Background job, job store and blob store contracts |
| `ReportExceptions.cs` | Error types |

## `src/ReportForge`

| Folder or file | Contents |
| :--- | :--- |
| `Configuration/` | `AddReportForge`, `AddRazorReport`, `AddBackgroundReportQueue` |
| `Rendering/` | `ReportEngine`; the `.cshtml` and `.razor` renderers; JSON to model; print CSS, paper sizes, watermark |
| `Compilation/` | Runtime compilation of templates. All use of the obsolete Razor API is in `RuntimeRazorTemplateCompiler.cs` |
| `Discovery/` | Report catalog and file watcher (events or polling) |
| `Assets/` | Serving and inlining local CSS, images and fonts |
| `Security/` | `ReportPathResolver` (keeps paths inside the reports directory) and tenant folders |
| `Preview/` | Studio endpoints, access rules, file editing, hot reload signal |
| `Preview/Studio/` | The studio page (`index.html`) and the bundled Monaco editor |
| `Queue/` | Background worker, job endpoints, in-memory job store, file blob store |
| `Testing/ReportVerifier.cs` | Renders every report as a check, for CI |
| `Testing/IReportFormatEditor.cs` | What the MCP write tools need from a format package (read, edit cells, upload); the Excel package implements it |
| `ReportRazorHelper.cs` | The `@Report` helper: images, QR codes |
| `build/AspNet.Core.ReportForge.targets` | Keeps `Reports/` out of the host build and copies it to the output |
| `skill/SKILL.md` | Report writing guide for AI assistants |

## Other packages

| Project | Files |
| :--- | :--- |
| `AspNet.Core.ReportForge.Playwright` | `ChromiumBrowserProvider` (one browser, replaced if it dies), `PlaywrightPdfConverter`, `PrintParameters` (streams the PDF), `ReportForgeBrowser` (installs Chromium) |
| `AspNet.Core.ReportForge.Gotenberg` | `GotenbergPdfConverter`, `DocumentPolicy` (scripts and outside hosts, per document), options and registration |
| `AspNet.Core.ReportForge.EntityFrameworkCore` | `EfStoredProcedureExecutor`, `DbDataReaderMapper`, `ProcedureParameters`, `ReportProcedure` (`.sp.json`), `SpPreviewHandler` (studio **Run SP**), `SpSchemaInspector`, `EfReportJobStore` (job records, and with `durable: true` the queue itself, in a database) |
| `AspNet.Core.ReportForge.Mcp` | `ReportTools` (the tools), `ReportForgeMcpExtensions` (endpoint and its access guard) |
| `AspNet.Core.ReportForge.Authentication` | `AddReportForgeAuthentication` builder, `Schemes` (API key, Basic, studio session), `Policies` (`ReportForgePolicies`), `Access` (`IReportUserAccessor`: user, tenant, roles), `Endpoints` (`MapStudioSessionEndpoints`, `RequireReportForge`) |

## `src/ReportForge.Excel`

| Folder | Contents |
| :--- | :--- |
| `Templates/` | `TemplatePackageInspector` (zip bombs, macros, external links), `TemplateGrammar` and `TemplateParser` (placeholders, regions), `TemplateStore` (cache, paths, `.meta.json`), the catalog file kind |
| `Binding/` | `ModelAccessor` (what a template may read), `JsonModelBinder` (`Complete`, `Exact`, `Lenient`), `ModelResolver` (row and cell limits), `CellValueWriter` (typed cells, no formula injection) |
| `Engine/` | `ExcelReportEngine` (slots, timeout, limits, telemetry), `ClosedXmlTemplateEngine` (fills a template, repeats rows), `StreamingExcelWriter` (large exports, written part by part) |
| `Studio/` | Preview, contract panel, sample builder, strict check, template upload and download behind the studio's Excel endpoints; `ExcelTemplateEditor`, which the MCP write tools use |
| `Testing/` | The checks `ReportVerifier` runs on Excel reports, the golden-file comparison, the MCP description |
| `Configuration/` | `AddExcelReports`, `AddExcelReport<TModel>`, options and their validation |
| `Diagnostics/` | Traces and metrics (`ReportForge.Excel`) |

The Excel parts of other packages: `Excel` queue jobs in `src/ReportForge/Queue`, `RenderExcelFromSpAsync`, `ToExcelReportAsync` and
`ExportToExcelAsync` in `src/ReportForge.EntityFrameworkCore/ExcelReportExtensions.cs`, `render_excel`, `read_excel_template`, `edit_excel_cells` and `upload_excel_template` in `src/ReportForge.Mcp`.

## `samples/ReportForge.DemoApp`

| Folder or file | Contents |
| :--- | :--- |
| `Program.cs` | Registration and sample endpoints; also `install-browser` and `verify` commands; with `Auth__ApiKey` set (plus optional Basic, JWT, OIDC) it also secures the studio, queue and MCP endpoints |
| `Reports/Invoice`, `Receipt`, `Ticket` | `.cshtml` reports with CSS and sample data |
| `Reports/Sales` | Report fed by a stored procedure, and `SalesSummary.xlsx`, an Excel template with its sample data |
| `Reports/Monthly` | CSS and sample data of the component report |
| `Reports/_Layouts`, `_Assets`, `_Fonts`, `_Tenants` | Shared layouts, files, Bengali font, tenant override |
| `Components/` | `.razor` report components |
| `Data/` | Demo `DbContext` and `setup.sql` |

## `tests`

| Project | Covers | Needs |
| :--- | :--- | :--- |
| `ReportForge.Tests` | Rendering, catalog, watcher, path safety, verifier | nothing |
| `ReportForge.IntegrationTests` | PDF output, studio and editor, queue, browser recovery | Chromium |
| `ReportForge.EntityFrameworkCore.Tests` | Result mapping; stored procedures; database job store, durable queue, restart and kill recovery | Chromium; SQL Server through `REPORTFORGE_TEST_SQL` |
| `ReportForge.Gotenberg.Tests` | Requests; comparison with Chromium | Chromium; server through `REPORTFORGE_TEST_GOTENBERG` |
| `ReportForge.Mcp.Tests` | Tools and endpoint guard | Chromium |
| `ReportForge.Excel.Tests` | Excel templates, limits and safety, studio (including in a real browser), queue, verifier, streaming | Chromium (installed by Playwright) |
| `ReportForge.Authentication.Tests` | API key, Basic, JWT, OIDC and Auto schemes; policies; studio session and shell | nothing |

Tests that need a server are skipped, visibly, when its variable is not set.

## A report folder in your application

```text
Reports/
├── _ViewImports.cshtml
├── _Layouts/               not listed as reports
├── _Assets/                shared CSS, images
├── _Tenants/{key}/...      replaces files for one tenant
└── Invoice/
    ├── Invoice.cshtml
    ├── Invoice.css
    ├── Invoice.sample.json  preview and test data
    └── Invoice.sp.json      optional stored procedure
```

## Open items

- CI runs Windows only by default. The vulnerable-package check runs on every system, but the SQL Server and Gotenberg tests, the LibreOffice check of the Excel demo workbook and packing run on Ubuntu only: choose `ubuntu` or `all` in Run workflow to include them.
- PDF output can be streamed, but memory still grows with the size of the HTML and assets going into Chromium.
- No source-generated JSON context. Native AOT is not claimed: MVC Razor does not support it.
- Background jobs are held in memory by default. `AddReportForgeEfCoreJobStore` keeps their records in a database; with `durable: true` (SQL Server) the database is the queue and unfinished jobs run again after a restart or crash, but a job is printed twice if the application dies while it is being printed (not if it dies after the PDF is stored). There is no S3 or Azure blob store, so with several instances the PDFs need a shared `IReportBlobStore`.
- Stored procedures are tested on SQL Server 2025 only. PDF/A output has not been validated for conformance.
- Razor runtime compilation is obsolete in .NET 10 and will need a replacement.

The original planning documents were removed from the working tree; they remain in git history up to commit
`e2a624b`.
