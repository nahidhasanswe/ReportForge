# AspNet.Core.ReportForge.Excel

> **Beta.** `0.1.0-beta.2` is a pre-release: the API can still change before 1.0. Install with `--prerelease`, for example
> `dotnet add package AspNet.Core.ReportForge.Excel --prerelease`.

Excel (`.xlsx`) output for [ReportForge](https://github.com/nahidhasanswe/ReportForge). A designer builds the workbook in
Excel; the application fills it from a .NET object or JSON. The core package gets no new dependencies.

```csharp
builder.Services.AddReportForge(o => o.ReportsDirectory = "Reports")
    .AddExcelReports(x => x.MaxConcurrentRenders = 2);

app.MapGet("/sales.xlsx", async (IExcelReportEngine excel, HttpResponse response, CancellationToken ct) =>
{
    response.ContentType = ReportFormats.ExcelContentType;
    await excel.RenderExcelToStreamAsync("Sales/MonthlySummary.xlsx", response.Body, model, cancellationToken: ct);
});
```
Prefer the stream overloads: the `byte[]` ones buffer the whole workbook.

## Templates
Put the `.xlsx` in the reports directory, beside a `{name}.sample.json`. Paths, tenant folders (`_Tenants/acme/...`), letter case and
reload on change follow the same rules as `.cshtml` reports. Files starting with `_`, `.` or `~$` are not reports.

| In a cell | Meaning |
| :--- | :--- |
| `{{Customer.Name}}` | The value of that path in the model |
| `Total for {{Name}}` | Text with values inside it (the result is text) |
| `{{Price:#,##0.00}}` | The value, and the number or date format of the cell (a whole-cell placeholder only) |
| `{{#Items}}` alone in column A, and `{{/Items}}` alone in column A below | The rows between them repeat for each item. Styles, row heights, formulas that refer to the rows, and conditional formats are kept. Merged cells above and below the region move with the rows; a merged cell inside the region is refused. A formula on another sheet that refers to rows of the region is refused (put the totals on the sheet of the region); one that refers to rows below it follows them |
| `{{Items.Qty}}`, `{{.}}` | A field of the current item; the item itself, for a list of values |

Not supported: pivot tables, nested or grouped regions, subtotals, column expansion. A placeholder is a lookup, never an expression.
Dates arrive in JSON as ISO-8601 text; written into a cell formatted as a date they become real dates.

## Model and JSON binding
A model is a .NET object (properties are read), a dictionary or a JSON document. `JsonModelBinding` is `Complete` (every placeholder
needs a value; the default), `Exact` (also no member that nothing reads: for CI) or `Lenient`. Register a type with
`AddExcelReport<TModel>("Sales/Summary.xlsx")` to bind JSON to it.

## Writing values
Everything is a typed cell. Text from data is text: a value starting with `=`, `+`, `-` or `@` is shown, not run (set
`FormulaInjection = UnsafeAllowFormulas` only for data you fully control). A `decimal` Excel cannot hold exactly (15 digits) is written as
text unless `DecimalPolicy` says otherwise. `DateTimeOffset` is written as its wall clock (or UTC with `DateTimeOffsetPolicy`).
Formulas are left for Excel to calculate on opening (`EvaluateFormulasOnSave` to calculate them here).

## Limits and options
All limits are on by default, and an oversized request fails before a workbook is built (`ReportLimitExceededException`).

| Option | Default |
| :--- | :--- |
| `MaxConcurrentRenders` | half the processors |
| `RenderTimeout`, `QueueWaitTimeout` | 30 s, 10 s |
| `MaxRows`, `MaxCells`, `MaxSheets` | 100,000; 1,500,000; 50 |
| `MaxOutputBytes` | 50 MB |
| `MaxStreamingRows` | 1,000,000 |
| `MaxTemplateBytes`, `MaxTemplateUncompressedBytes`, `MaxTemplateEntries`, `MaxTemplateCompressionRatio` | 10 MB, 200 MB, 2,000, 100 |
| `MaxJsonBytes`, `MaxJsonDepth` | 20 MB, 64 |
| `MemoryLoadRejectThreshold` | 0.85 (a render is refused while memory use is above it) |

Each render holds the whole workbook in memory (about 8 KB a row at 10 columns): size `MaxConcurrentRenders` for the largest report.

## Large exports
Mark a template as an export with `{name}.xlsx.meta.json` containing `{ "mode": "stream" }`. The template has one sheet: a header, and one
row of placeholders, one per cell. `IExcelExportEngine.ExportAsync` writes rows as they are read, with flat memory (500,000 rows of 10
columns: about 3.5 seconds).
**Carried into an export:** the sheet's name and visibility, styles and theme, column widths, frozen panes and other sheet views, header rows
(with their merged cells, and empty rows between them and the placeholder row), the auto filter (widened to the last row), print options,
margins, page setup and header/footer. **Not carried:** conditional formats, data validations, hyperlinks, defined names (so print titles and
named ranges), images, charts, tables, totals or notes below the placeholder row (refused), comments, document properties and any other part
of the template. Limits: `MaxStreamingRows` (default 1,000,000), `MaxOutputBytes` (compressed file, default 50 MB) and
`MaxStreamingUncompressedBytes` (sheet XML before compression, default 1 GB, so that repetitive data cannot make a small file that is huge
when opened). Text with a lone surrogate is refused with `ReportModelException` naming the row and column, not changed.

## Where it connects
- **Studio:** `/report-studio` lists Excel reports, previews each sheet, shows which placeholders have values, generates a sample, runs a strict check and downloads the file. With template editing on (see below) it also uploads templates.
- **Background queue:** `ReportJobSubmission.Format = ReportFormat.Excel` (the HTTP endpoints choose it from the `.xlsx` extension); `ReportQueueOptions.ExcelTimeout`.
- **CI:** `ReportVerifier.VerifyAsync` binds under `Exact`, renders, validates the file, and looks for error cells and external content. `CompareGoldenFiles` compares with `{name}.expected.xlsx`.
- **AI assistants:** the MCP server's `render_excel` describes the workbook as text. With `AllowWrites` (Development only) it can also read, edit and upload templates; see the MCP package's README.
- **Databases:** `RenderExcelFromSpAsync`, `ToExcelReportAsync` and `ExportToExcelAsync` in the EF Core package.
- **Telemetry:** an `ActivitySource` and a `Meter` named `ReportForge.Excel` (renders, outcomes, rows, cells, output size, queue time).

## Changing a template from the studio
Excel has no cell editor in the studio: design the workbook in Excel and upload it. With `StudioAllowEditing = true` (Development only, the same switch as the
text editor, behind the same access checks) the studio shows **Replace .xlsx** for the open report and **Upload .xlsx** for a new one (or drop a file on the
preview or the file list). A replace names the version you were looking at, so a template changed on disk meanwhile is not overwritten.

A file is saved only if it passes the checks every template passes before it is opened (size, zip limits, macros, links to other files, embedded objects)
and its placeholders parse; otherwise nothing is written and the problems are listed. Uploads are limited to `MaxTemplateBytes`, go through the render
limits, and are logged with the user. There is no backup of the replaced file: keep templates in source control, or use **Download** first.
Sidecars (`.sample.json`, `.xlsx.meta.json`) are not part of an upload. **Download current** gives the template file itself, not a render of it.

The refusal says what is wrong. A file that is an Apple Numbers document, an OpenDocument `.ods` or an old `.xls` under an `.xlsx` name is named as
such (in Numbers use File > Export To > Excel). A path may not have a folder or file name starting with `_` or `.`, or a lock-file name (`~$...`):
those are never reports.

The preview is an approximation of how Excel shows the sheet: fills, fonts, borders, column widths, merged cells and frozen rows are drawn, and a
workbook's own colour list (Numbers writes one) is honoured. Conditional formats, charts and images are not drawn.

### Changing a template from an AI assistant
The MCP package has `read_excel_template`, `edit_excel_cells` and `upload_excel_template`. They write only when `AddReportForgeMcp(o => o.AllowWrites = true)`,
`StudioAllowEditing` and the Development environment are all set, they use the same checks and version rule as the studio, and a signed-in user with a
tenant cannot use them. See the [MCP package's README](../ReportForge.Mcp/README.md#changing-excel-templates).

## Security
- **Who can write templates:** only the studio upload and the MCP write tools do, both off unless editing is switched on and the application runs in Development. A template is a file in your reports directory, as trusted as the application's own code. It is still
  checked before it is opened: zip bombs (size, entry count, compression ratio), macros, external links, embedded objects, form
  controls, data connections, pivot tables, slicers and SVG, EMF and WMF images are refused, as is any DTD or external entity in its XML.
- **Data cannot reach beyond the model:** a placeholder reads public properties, dictionary keys and JSON members, never methods,
  types or reflection.
- **Errors** name the cell and the kind of value, never the value. A failure inside the libraries is reported without their message.
- **Output:** no document properties from the template are kept (author, title, subject, keywords, company and custom properties are cleared or replaced, and cell comment authors become `ReportForge`; the text of comments is kept); the studio preview is built from encoded text in a frame without scripts.

Third-party licences: `third-party/ThirdPartyNotices.txt` in this package. Real Excel and LibreOffice have not been used in the automated
tests: they check files with the Open XML validator and by reading them back. Open a generated workbook in Excel when you introduce a new template.
