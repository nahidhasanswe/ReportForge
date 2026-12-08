# Aligning the Code with `final_plan.md`

Compared against `main` at commit `84209e5`; rows changed by later steps are updated. `final_plan.md` itself is unchanged.

## 1. Summary

`final_plan.md` is a much larger product than what is built. The core is there (folder templates, PDF,
catalog, watcher, studio). Missing: the package split, `.razor` components, Gotenberg, EF Core stored
procedures, background jobs, streaming and merging, tenants, helpers and AI tooling.

## 2. Gap Analysis

**Done** = works and tested. **Partial** = some of it. **Missing** = not started.

| § | Item | Status | Notes |
| :--- | :--- | :--- | :--- |
| 1 | `ReportForge.Abstractions` package | Done | Step B |
| 1 | `ReportForge.Playwright` package | Done | Step B; namespaces are `ReportForge` and `ReportForge.Pdf` |
| 1, 2 | `.cshtml` rendering: layouts, sections, partials, typed and dynamic models | Done | |
| 1, 2 | `IReportRenderer` strategy and `.razor` component renderer | Done | Steps B and E; components are registered by name |
| 1, 2 | Tenant overrides (`_Tenants/`) | Done | Step D: templates, layouts, partials and assets |
| 1 | Catalog, debounced watcher, live reload | Done | |
| 1 | Source-generated JSON context | Missing | |
| 3 | Gotenberg provider | Done | Step H, tested with 8.40. PDF/A-2b and 3b produced; conformance not validated |
| 3 | `RenderPdfToStreamAsync`, `RenderMergedPdfAsync` | Done | Step C. "Zero-LOH" holds for PDF output only, see section 7 |
| 3 | Playwright page pool, hosted lifecycle service | Different | Fresh context per document, lazy start, crash recovery |
| 4 | EF Core stored procedure library | Done | Step F; tested on SQL Server 2025 only. Interface differs slightly: `ResultSet` list, `FindReportProcedureAsync` |
| 5 | Background queue, job endpoints, blob store | Done | Step G: in memory, local disk, SSE (no SignalR); no S3 or Azure store |
| 6 | Local CSS, fonts and images; `document.fonts.ready`; print defaults | Done | Bengali checked by eye on macOS with the bundled font; Arabic and CJK use system fonts |
| 6 | Base64 inlining (`InlineLocalAssets`) | Done | Step D |
| 6 | Watermarks | Done | Step D |
| 6 | `@Report` helper: images, QR codes, page numbers | Done | Step D; page number placeholders are `PdfPageFields`, for header and footer only |
| 7 | Studio: HTML/PDF, JSON editor, save sample, live reload | Done | |
| 7 | Studio: tenant switcher, **Run SP** | Done | Steps D and F |
| 7 | `SKILL.md`, development MCP endpoint | Done | Step I; the skill is copied on request, MCP is a separate package |
| 8 | `.AddPlaywrightPdfConverter()` builder style | Done | Step B |
| 8 | `ReloadMode` (`Watch` / `OnDemand`) | Done | Step D |
| 9 | `ReportVerifier` CI helper | Done | Step I |
| 9 | NuGet packaging | Done | Packs, installs, has guides and an MIT licence; not published; CI written but never run |

**Built but not in `final_plan.md`** (keep, and add to the plan): template editor in the studio, studio access
rules, `AllowedHosts`, JavaScript off by default, timeouts and crash recovery, polling watcher, header and
footer options, build targets that keep templates out of the host build.

## 3. Parts of `final_plan.md` to Change

These would not work, or are unsafe, as written.

| § | As written | Problem | Proposed change |
| :--- | :--- | :--- | :--- |
| 6 | `<base href="file:///...">` | Tested in Phase 0: assets do not load | Keep the current request routing |
| 8 | `app.UseReportForgePreview()` | Cannot carry an authorization policy | Keep `MapReportForgeStudio()` |
| 1, 2 | "100% Native AOT"; AOT-compatible rendering | [MVC is not supported with Native AOT](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/native-aot?view=aspnetcore-10.0), so the `.cshtml` engine cannot be | Promise trim/AOT safety for `Abstractions` only; test the component renderer before claiming anything |
| 3 | "Zero-LOH streaming" on 200 pages | Playwright's `PdfAsync` returns a whole `byte[]` | Spike Chromium's chunked PDF output over a DevTools session; otherwise promise a stream API, not zero allocation |
| 3 | Page pool | Reused pages can leak state between reports | Keep a fresh context; pool only if measurements justify it |
| 3 | Gotenberg is a one-line swap | It [stores uploads in one flat folder](https://gotenberg.dev/docs/convert-with-chromium/screenshot-html); JavaScript and host blocking are set differently | Rewrite or inline asset paths; document the differences |
| 3 | PDF/A-4 through Gotenberg | [Supported](https://gotenberg.dev/docs/chromium/convert-html), but font fidelity after conversion is unverified | Test with the Bengali font |
| 3 | Merged PDFs | Chromium cannot merge | Use PdfPig's merger (already used in tests) |
| 6 | `@Report.PageNumber()` in the body | Body content cannot know its page number | Offer it for header/footer templates only |
| 7 | `SKILL.md` in `contentFiles` | NuGet keeps these files in its package cache, so assistants will not see them in the project | Add a command that copies it into the repository |
| 4, 7 | **Run SP** from the studio | Procedures can change data | Off by default, Development only, only procedures named in `*.sp.json`, which the studio cannot edit; use a read-only database login |
| 5 | In-memory job channel | Jobs are lost on restart and invisible to other instances | State this; keep a job store interface |
| 5 | Job endpoints | Anyone with a job id could download | Require authorization and check the owner; add expiry |
| 5 | SSE or SignalR | Two mechanisms to build | SSE plus `GET /jobs/{id}` |

## 4. Roadmap

Size: S, M, L (relative).

| Step | Work | Size | Done when |
| :--- | :--- | :--- | :--- |
| **A. Baseline** | CI, Linux container run of the existing tests | S | All tests pass on Linux. **Done for Linux (arm64 container); CI not yet run, no remote** |
| **B. Package split** | `Abstractions`, core, `Playwright`; builder API; `IReportRenderer`; public asset access for converters | M | Core has no Playwright dependency; existing tests pass. **Done** |
| **C. Streaming and merge** | Spike first; `RenderPdfToStreamAsync`, `RenderMergedPdfAsync` | M | 200-page PDF streams; memory measured and recorded. **Done** (section 7) |
| **D. Authoring features** | Tenant overrides, `@Report` (images, QR), watermarks, asset inlining, `ReloadMode`, studio tenant switcher, demo receipt layout and Bengali font | L | Each shown in the demo with tests; tenant keys cannot traverse paths. **Done** |
| **E. Razor components** | `RazorComponentRenderer`, registration, studio listing | M | A `.razor` report renders to PDF with CSS and sample data. **Done**; AOT not claimed |
| **F. EF Core** | New package: executor, mapper, parameter conversion, `*.sp.json`, schema inspector, **Run SP** | L | Single and multi-result procedures render, tested on a real SQL Server. **Done** |
| **G. Background queue** | Queue, worker, endpoints, local blob store, authorization | M | Enqueue, status, download, ownership and restart behaviour tested. **Done** |
| **H. Gotenberg** | New package, asset handling, PDF/A | M | Same sample reports pass on both providers. **Done** (same pages, sizes and letters; layout not compared pixel by pixel) |
| **I. Tooling and release** | `ReportVerifier`, `SKILL.md`, MCP endpoint, package READMEs, licence | M | A fresh app installs the packages and passes verification. **Done** |

**Why this order:** A exposes platform problems early. B changes public APIs, which is cheap now (nothing is
published) and expensive later. F is placed before Gotenberg because it adds new capability rather than a
second way to do an existing one; swap them if containers matter more.

## 5. Needed Along the Way

| Need | Step |
| :--- | :--- |
| Docker images (.NET, Chromium) | A |
| CI service (GitHub Actions assumed; no remote is set up) | A |
| QR code library (QRCoder proposed) and Noto Sans Bengali font | D |
| SQL Server container (may need emulation on Apple Silicon) | F |
| Gotenberg container | H |
| MCP server library | I |
| Licence for your packages | I |

## 6. Decisions

| Decision | Proposed |
| :--- | :--- |
| Scope | Do all of it, in steps, each reviewable and committed separately |
| Database | SQL Server only at first |
| Native AOT | Contracts only |
| S3 and Azure Blob stores | Interface and local disk now; cloud stores later as separate packages |
| Development MCP endpoint | Last, off by default, behind the studio's access rules |

## 7. Step C Measurements

Chromium's print result is now read in 30 KB pieces into a temporary file, using the same command Playwright
sends (page layout and file size were identical in 23 combinations of settings).

Managed memory allocated while rendering one document (macOS arm64, Release, one run each):

| Report | PDF size | Before | `byte[]` now | Stream now |
| :--- | :--- | :--- | :--- | :--- |
| Text, 200 pages | 0.4 MB | 37 MB | 34 MB | 33 MB |
| Text, 2000 pages | 3.8 MB | 302 MB | 284 MB | 281 MB |
| 20 pages of photos | 14.3 MB | 365 MB | 254 MB | 260 MB |

Reading the output alone stays at about 8 MB of heap growth with no large-object allocations, up to 6000 pages.

**The rest is input.** Playwright sends the HTML and each intercepted asset to Chromium as Base64 inside JSON,
copying them several times in .NET. `final_plan.md`'s "zero-LOH streaming on 200 pages" is therefore **not met**
end to end. Meeting it would need Chromium to fetch the document and assets itself, for example from a
loopback-only server with a one-time address. That opens a listening port, so it is a separate decision.
