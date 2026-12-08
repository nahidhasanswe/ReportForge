# Phase 0 Results (2026-12-08)

Environment: macOS arm64, .NET SDK 10.0.404, Microsoft.AspNetCore.Mvc.Razor.RuntimeCompilation 10.0.15,
Microsoft.Playwright 1.65.2.

## Verdict
Both approaches work. Proceed to Phase 1 with the solution plan's design.

## Confirmed
All 17 checks passed in a host that installs the library as a NuGet package, both from the build output
and from a published app using a reports folder outside the app directory:

- Typed model (DTO from the host assembly) and dynamic model
- Layout, section, partial, `_ViewImports`, `_ViewStart`
- Template added or edited after startup is picked up without restart
- Compile errors report the template line number
- Path guard rejects a sibling folder and an absolute path
- Request routing loads CSS, SVG image and web font; other hosts are blocked
- A4 and 80mm page sizes from CSS `@page`
- 20 concurrent PDFs (without throttling)

## Findings that affect the build
1. **`file://` base href fails.** With `SetContentAsync`, the image, font and stylesheet did not load.
2. **The targets file is required.** With it excluded, a broken template fails the host build (CS0103).
3. **No host project settings were needed** for runtime compilation; `refs/` was published automatically.
4. **Mount reports under a virtual prefix** (`/__reports__`) to avoid collisions with host views.
5. **Layout and partial paths are relative** (`../_Layouts/_A4.cshtml`).
6. **Shared assets can use root-relative URLs** (`/_Assets/...`) for PDF. HTML preview must rewrite them.
7. **For Phase 5:** also ship the targets under `buildTransitive/`. A demo app using a `ProjectReference`
   must import the targets file explicitly.

## Not tested
Linux/Docker, Windows, symlink escapes, throttling, browser crash recovery, header/footer templates.

## Experiment code
The throwaway code was removed after Phase 1. It is in commit `e1d873a` under `spikes/`
(`git show e1d873a:spikes/Spike.Lib/SpikePdf.cs` shows the PDF routing approach for Phase 2).
