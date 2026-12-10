<p align="center">
  <img src="https://raw.githubusercontent.com/nahidhasanswe/ReportForge/develop/assets/logo/logo-mark-512.png" alt="ReportForge" width="96">
</p>

# AspNet.Core.ReportForge.Abstractions

> **Beta.** `0.1.0-beta.1` is a pre-release: the API can still change before 1.0. Install with `--prerelease`, for example
> `dotnet add package AspNet.Core.ReportForge.Abstractions --prerelease`.

The contracts of [ReportForge](#related-packages): interfaces, options, records and exceptions, with no rendering
code. Trim and Native AOT safe.

## When to use it
Reference it from class libraries that **ask for** reports (or implement a converter or store) but should not
depend on the rendering engine. An application that renders adds `AspNet.Core.ReportForge` instead, which includes this package.

    dotnet add package AspNet.Core.ReportForge.Abstractions

## Using it from a library
```csharp
using AspNet.Core.ReportForge;

public sealed class InvoiceMailer(IReportEngine reports)
{
    public Task<byte[]> CreateAttachmentAsync(object invoice, CancellationToken ct) =>
        reports.RenderPdfAsync("Invoice/Invoice.cshtml", invoice, cancellationToken: ct);
}
```

## What is inside

| Contract | Purpose |
| :--- | :--- |
| `IReportEngine` | Render to HTML, PDF, a stream, or one merged PDF |
| `RenderOptions`, `PdfRenderOptions` | Tenant, watermark, page size, margins, header, footer, scripts, timeout, PDF/A |
| `IReportCatalog` | The reports available, and changes to them |
| `IPdfConverter` | Turn HTML into a PDF: implement it to add another engine |
| `IReportRenderer` | Turn a report into HTML: implement it to add another template format |
| `IReportAssetProvider` | How a converter loads a report's files |
| `IReportQueue`, `IReportJobStore`, `IReportBlobStore` | Background reports and where they are kept |
| `ReportForgeOptions`, `ReportQueueOptions` | Settings |

## Writing a converter
```csharp
using AspNet.Core.ReportForge;

public sealed class MyPdfConverter(IReportAssetProvider assets) : IPdfConverter
{
    public Task<byte[]> ConvertAsync(PdfConversionRequest request, CancellationToken cancellationToken = default)
    {
        // request.Html is the finished document. Load referenced files only through the provider,
        // passing request.Options.Tenant, so that nothing outside the reports folder is read.
        ReportAsset? stylesheet = assets.Find("Invoice/Invoice.css", request.Options.Tenant);
        throw new ReportPdfException("Not implemented.");
    }
}
```
Register it with `services.AddSingleton<IPdfConverter, MyPdfConverter>()` after `AddReportForge`.
A converter is responsible for the script and network rules in `PdfRenderOptions` and
`ReportForgeOptions.AllowedHosts`, and should refuse settings it cannot honour (such as `PdfA`).

## Exceptions
All derive from `ReportException` except the last.

| Exception | Meaning |
| :--- | :--- |
| `ReportPathException` | The path is not allowed |
| `ReportNotFoundException` | No such report |
| `ReportCompilationException` | The template does not compile; see `Diagnostics` |
| `ReportModelException` | The data does not fit the report |
| `ReportPdfException` | The PDF could not be produced |
| `ReportQueueFullException` | The background queue or the user's share is full |

## Related packages
`AspNet.Core.ReportForge` (rendering), `AspNet.Core.ReportForge.Playwright` and `AspNet.Core.ReportForge.Gotenberg` (PDF),
`AspNet.Core.ReportForge.EntityFrameworkCore` (stored procedures), `AspNet.Core.ReportForge.Mcp` (AI assistants).

## Licence
MIT. Copyright (c) 2026 Nahid Hasan.
