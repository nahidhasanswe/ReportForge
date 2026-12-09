# AspNet.Core.ReportForge.Playwright

PDF output for ReportForge using headless Chromium inside your application's machine, through Playwright.

## Install and set up

    dotnet add package AspNet.Core.ReportForge.Playwright

```csharp
using AspNet.Core.ReportForge;

builder.Services.AddReportForge().AddPlaywrightPdfConverter();
```
Install Chromium once per machine, with the same package version your application uses:
```csharp
if (args is ["install-browser"]) return ReportForgeBrowser.Install();
```
On Linux, run `ReportForgeBrowser.Install(withSystemDependencies: true)` as root, and install the fonts your
reports rely on. In a Dockerfile, do this in a build step after publishing.

## Use
```csharp
byte[] pdf = await reports.RenderPdfAsync("Invoice/Invoice.cshtml", model, new PdfRenderOptions
{
    PageFormat = "A4",
    Landscape = false,
    Margins = PdfMargins.All("15mm"),
    FooterHtml = $"<div style=\"font-size:9px;width:100%;text-align:center\">{PdfPageFields.PageNumber}</div>",
});
```
CSS `@page` in the report wins over page size and margins. Header and footer need inline styles with a font size,
are drawn inside the margins and cannot load report files.

## Behaviour
- Chromium starts on the first render and is restarted if it crashes; the interrupted render is tried once more.
- Each document gets a fresh browser context: no shared cache or cookies.
- Report files are served by intercepting requests; nothing listens on the network.
- **Other websites are blocked** unless in `ReportForgeOptions.AllowedHosts`. Chromium itself is started without a
  usable network (a proxy that leads nowhere, no direct WebRTC), so scripts cannot get round this with workers or
  WebRTC; allowed resources are fetched by your application, directly, without the system's proxy. A proxy argument
  of your own in `BrowserArguments` removes this protection.
- A browser that stops answering is replaced after a render times out or is cancelled.
- **JavaScript is off** unless `PdfRenderOptions.EnableJavaScript`; with scripts, `WaitForSelector` delays printing.
- `MaxConcurrentPdfRenders` and `PdfTimeout` (or `PdfRenderOptions.Timeout`) limit the load.

## Containers
Some container hosts need extra Chromium arguments:
```csharp
builder.Services.AddReportForge()
    .AddPlaywrightPdfConverter(o => o.BrowserArguments.Add("--disable-dev-shm-usage"));
```
Avoid `--no-sandbox` unless you accept running the browser without its protection.

## Limitations
- PDF/A is not produced; setting `PdfA` throws. Use `AspNet.Core.ReportForge.Gotenberg`.
- The PDF can be streamed out, but the HTML and assets going in are held in memory several times over.
- The PDF is first written to the temporary folder (readable only by the application's user), which must be writable.

## Licence
MIT. Copyright (c) 2026 Nahid Hasan.
