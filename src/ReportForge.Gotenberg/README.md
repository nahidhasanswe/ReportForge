# AspNet.Core.ReportForge.Gotenberg

PDF output for ReportForge through a [Gotenberg](https://gotenberg.dev) 8 server. Chromium runs in its own
container, and PDF/A is available. Tested with Gotenberg 8.40.

## Install

    dotnet add package AspNet.Core.ReportForge.Gotenberg

## Try it locally
    docker run --rm -p 127.0.0.1:3000:3000 gotenberg/gotenberg:8

```csharp
using AspNet.Core.ReportForge;

builder.Services.AddReportForge().AddGotenbergPdfConverter("http://127.0.0.1:3000");
```
This replaces any other converter. Rendering code does not change.

## Production
**The server receives your reports and their data.** Keep it on a private network, use HTTPS across any other,
and never expose it to the internet. Set the `GOTENBERG_API_BASIC_AUTH_USERNAME` and
`GOTENBERG_API_BASIC_AUTH_PASSWORD` environment variables on it and run:

    gotenberg --api-enable-basic-auth --chromium-deny-private-ips=true --api-disable-download-from=true
              --webhook-disable=true --api-timeout=300s

```csharp
builder.Services.AddReportForge().AddGotenbergPdfConverter("http://gotenberg:3000", o =>
{
    o.Username = builder.Configuration["Gotenberg:Username"];
    o.Password = builder.Configuration["Gotenberg:Password"];   // keep it in secret configuration
});
```
- `--api-timeout` (default 30s) must cover `PdfTimeout`, and 5 minutes if you use background reports.
- With `--chromium-deny-private-ips`, an internal host in `AllowedHosts` also needs `--chromium-allow-list`.
- `AllowedHosts` entries may be names of letters, digits, `-` and `.`, or IPv4 addresses. Chromium cannot express
  others, such as IPv6 addresses or names with `_`, in the policy applied to the document: they stay blocked and a
  warning is logged.

## JavaScript
Renders that set `EnableJavaScript` are **refused** unless you opt in:
```csharp
builder.Services.AddReportForge().AddGotenbergPdfConverter("http://gotenberg:3000", o => o.AllowJavaScript = true);
```
A script can navigate the page to any address the server can reach, and that page is then printed. The rules added
to each document cannot prevent navigation, so `AllowedHosts` does not apply to it. Before opting in, restrict the
server itself (`--chromium-allow-list` or `--chromium-deny-list`, and `--chromium-deny-private-ips`), and never feed
untrusted text into scripts.

## PDF/A
```csharp
var archive = await reports.RenderPdfAsync("Invoice/Invoice.cshtml", model,
    new PdfRenderOptions { PdfA = "PDF/A-2b" });
```
`PDF/A-2b` and `PDF/A-3b` are tested to be produced with fonts embedded. Conformance has **not** been checked with
a validator; use one such as veraPDF if you depend on it. PDF/A documents cannot be merged.

## What differs from in-process Chromium
- Gotenberg keeps uploads in one flat folder, so referenced files are uploaded under new names: stylesheets,
  `src` of images and scripts, video posters, and CSS `url()`. **`srcset`, `<object data>`, SVG `<use>` and paths built by scripts are not found.** For `<use>`, put the symbols in
  the report or its layout and refer to them as `#id`: Gotenberg's Chromium does not draw a sprite from another file.
- Script and site rules are applied by a Content Security Policy added to each document. With scripts off, frames
  and `<object>` are blocked too. A `<meta http-equiv="refresh">` is not stopped by it.
- Fonts not shipped with your reports come from the server's image, so output can differ.

## Errors
`ReportPdfException` explains refusals: `401` credentials, `503` too slow or overloaded.

## Licence
MIT. Copyright (c) 2026 Nahid Hasan.
