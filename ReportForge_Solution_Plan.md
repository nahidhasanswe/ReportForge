# ReportForge: Solution Plan

Companion to `ReportForge_Implementation_Plan.md` (the "original plan"). The product scope and overall architecture stay the same. This document records what must change before coding and gives a revised build order.

---

## 1. Verdict

The design is sound: a Razor Class Library, file-based discovery, a pluggable PDF converter and an embedded preview studio. Four points need correcting first, because building as written would cause rework or a security hole.

| # | Issue | Impact | Change |
| :--- | :--- | :--- | :--- |
| 1 | Razor runtime compilation is obsolete since .NET 10 (`ASPDEPR003`) | The core engine depends on a deprecated API | Isolate it behind `ITemplateCompiler` |
| 2 | `<base href="file:///...">` with in-memory HTML | Local CSS, images and fonts are unlikely to load | Serve assets from a virtual origin |
| 3 | `StartsWith(reportsRoot)` path check | Sibling folders such as `Reports-secret` pass | Compare using relative paths |
| 4 | `RequireAuthorization` with `app.UseReportForgePreview()` | Middleware registration cannot carry an endpoint policy | Use `MapReportForgeStudio()` |

---

## 2. Required Design Changes

### 2.1 Razor compilation

Microsoft marks runtime compilation [obsolete in .NET 10](https://learn.microsoft.com/en-us/aspnet/core/breaking-changes/10/razor-runtime-compilation-obsolete?view=aspnetcore-10.0) and recommends Hot Reload and build-time compilation. Neither covers templates dropped into a folder at runtime. There is also an [open proposal to remove it in .NET 12](https://github.com/dotnet/aspnetcore/issues/70912).

| Option | For | Against |
| :--- | :--- | :--- |
| **A. Keep the package behind an interface (recommended)** | Fastest; full MVC Razor features | Deprecated; must be replaced later |
| B. Own compiler (Razor language packages + Roslyn) | No dependency on the deprecated package | Much more work; layouts, sections and partials need care |
| C. Build-time compilation only | Fully supported | Loses the drop-in folder feature |

Take option A: target `net10.0`, suppress `ASPDEPR003` only inside `RuntimeRazorTemplateCompiler`, and keep every other class independent of it. Option B becomes a later replacement of that one class.

**Host build conflict.** The Web SDK compiles every `.cshtml` in the project, including `Reports/`. A template error would then break the host build. The NuGet package should ship a `build/ReportForge.targets` that removes `Reports/**` from Razor compilation and copies it to the output and publish folders.

### 2.2 Asset resolution

HTML loaded with `SetContentAsync` has no `file://` origin, so Chromium blocks local file references (confirmed in Phase 0). A `file://` base also fails in the browser-based HTML preview.

Replace it with one virtual origin:

- **PDF:** navigate to `https://reportforge.local/{reportFolder}/` and answer requests with `Page.RouteAsync`, reading from the reports root through the path guard. Block all other hosts unless allow-listed.
- **HTML preview:** set the base to `/report-studio/assets/{reportFolder}/`.
- **Authoring rule:** report CSS uses relative paths (`Invoice.css`). Shared assets use root-relative URLs (`/_Assets/print-base.css`), which the HTML preview rewrites.
- `InlineLocalAssets = true` stays as an option for self-contained HTML output (not built yet; deferred from Phase 2).

### 2.3 Path safety

```csharp
var full = Path.GetFullPath(Path.Combine(root, requested));
var rel  = Path.GetRelativePath(root, full);
bool inside = rel != ".." &&
              !rel.StartsWith(".." + Path.DirectorySeparatorChar) &&
              !Path.IsPathRooted(rel);
```

Also resolve symlinks, and restrict extensions per operation (render: `.cshtml`; save: `*.sample.json`; assets: CSS, images, fonts). Build this in Phase 1, not Phase 5.

### 2.4 Preview Studio security

- Register with `app.MapReportForgeStudio("/report-studio").RequireAuthorization("AdminPolicy")`.
- Outside `Development`, answer every request with 403 unless a policy is set. (Changed from "refuse to start": the policy is attached after mapping, so a per-request check is the reliable place.)
- Without a policy, accept only requests from the same machine unless `StudioAllowRemoteAccess` is set.
- Protect `POST` endpoints against cross-site requests (require a custom header and check the origin).
- Show rendered HTML in a sandboxed `iframe`.
- Document that **templates are executable C#**. Only trusted people may write to `Reports/`.

---

## 3. Gaps to Fill

| Area | Addition |
| :--- | :--- |
| Public API | Separate `RenderPdfAsync(path, object)` from `RenderPdfFromJsonAsync(path, json)`; accept `CancellationToken` everywhere |
| Dynamic models | Detect untyped pages as `RazorPage<object>`; keep decimals exact; document that a missing `ExpandoObject` property throws |
| Typed models | Case-insensitive `System.Text.Json`, string enums; DTO namespaces via `_ViewImports.cshtml` |
| Razor conventions | Support `_ViewImports` and `_ViewStart`; exclude `_*` folders as well as files; define partial lookup paths |
| Reports outside content root | Register a `PhysicalFileProvider` for the reports root |
| Layout badge | Reading top lines is best effort only (`_ViewStart` or conditional layouts will be missed) |
| Page headers and footers | Page numbers and repeating header/footer options |
| PDF settings | Set `PrintBackground = true`; wait for load and `document.fonts.ready` instead of relying on `NetworkIdle` |
| Browser reliability | Lazy start, restart after a crash, render timeout, new browser context per render |
| JavaScript in reports | Off by default, opt-in for chart libraries |
| Chromium install | The package cannot assume it is present; provide an install command that does not need PowerShell, and a clear error when missing |
| File watching | Handle rename-based saves; offer polling for Docker bind mounts |
| Testing | Add test projects (missing from the original structure) |

Added to the original structure:

```text
src/ReportForge/
  Compilation/   ITemplateCompiler.cs, RuntimeRazorTemplateCompiler.cs
  Security/      ReportPathResolver.cs
  Assets/        ReportAssetProvider.cs        # shared by PDF routing and preview
  build/         ReportForge.targets
tests/
  ReportForge.Tests/               # unit: binder, catalog, path guard
  ReportForge.IntegrationTests/    # render and PDF tests with Chromium
```

---

## 4. Revised Roadmap

| Phase | Work | Done when |
| :--- | :--- | :--- |
| **0. Spikes (done)** | Prove (a) runtime compilation from an external folder on .NET 10, including from a packed NuGet in a fresh app, and (b) CSS, image and font loading through request routing | Both passed; see `docs/PHASE0_RESULTS.md` |
| **1. Core engine (done)** | Solution skeleton, options, path resolver, compiler, renderer, model binder, `RenderHtmlAsync` | Tests pass for typed and dynamic models, layouts, sections, partials; traversal tests are rejected |
| **2. PDF pipeline (done)** | Browser lifecycle, converter, asset provider, print defaults, headers and footers | 20 concurrent renders succeed; A4 and 80mm samples have correct page sizes; recovery after a killed browser |
| **3. Catalog and watcher (done)** | Discovery, sample pairing, debounced watcher | Adding, editing, renaming and deleting files is reflected without restart |
| **4. Preview Studio (done)** | Endpoints, SSE, embedded UI, error overlay, security controls | Preview refreshes in about 1s; sample JSON saves; unauthorised access is refused |
| **4b. Template editing in the studio** (proposed) | See `docs/STUDIO_EDITOR_PLAN.md` | Templates and CSS can be edited and previewed in the studio |
| **5. Packaging** | Targets file, embedded manifest, README, Dockerfile, CI | A fresh app installs the `.nupkg` and renders a PDF, locally and in a Linux container |

PDF comes before the catalog (swapped from the original) because it carries more technical risk. Each phase extends the demo app, so there is always something runnable.

---

## 5. Local Environment

Checked on this machine: .NET SDK 10.0.404 and 11.0.100, macOS arm64, Docker and git installed. PowerShell (`pwsh`) is not installed. Phase 0 installed Playwright's headless Chromium. The folder became a git repository at the start of Phase 1.

---

## 6. Open Decisions

| Decision | Proposed default |
| :--- | :--- |
| Target framework | `net10.0` only |
| Compilation approach | Option A |
| Who writes templates | **Decided:** trusted developers only |
| JavaScript in reports | Opt-in |
| Headers, footers, page numbers | Included in version 1 |
