---
name: reportforge
description: Write or change ReportForge reports (.cshtml templates in the Reports folder, their CSS and sample JSON, PDF page layout). Use when creating, editing or debugging a report or its PDF output.
---

# Writing ReportForge reports

## Layout of the reports folder
```text
Reports/
  _ViewImports.cshtml          shared @using and @inject
  _Layouts/  _Partials/        shared layouts and partials
  _Assets/   _Fonts/           shared images, CSS, fonts
  _Tenants/{key}/...           per-tenant replacements, same relative paths
  Invoice/Invoice.cshtml       a report
  Invoice/Invoice.css          its styles
  Invoice/Invoice.sample.json  its sample data (required for verification)
  Invoice/Invoice.sp.json      optional: stored procedure that feeds it
```
Names starting with `_` or `.` are not reports.

## A complete report
`Reports/Order/Order.cshtml`
```cshtml
<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="utf-8">
    <link rel="stylesheet" href="Order.css">
</head>
<body>
    <h1>Order @Model.Number</h1>
    <table>
        <thead><tr><th>Item</th><th>Quantity</th></tr></thead>
        <tbody>
        @foreach (var line in Model.Lines)
        {
            <tr><td>@line.Name</td><td>@line.Quantity</td></tr>
        }
        </tbody>
    </table>
</body>
</html>
```
`Reports/Order/Order.css`
```css
@page {
    size: A4;
    margin: 18mm 15mm;
    @bottom-right { content: "Page " counter(page) " of " counter(pages); font-size: 9pt; }
}
table { width: 100%; border-collapse: collapse; }
```
`Reports/Order/Order.sample.json`
```json
{ "Number": "A-100", "Lines": [ { "Name": "Widget", "Quantity": 3 } ] }
```

## Rules that cause most mistakes
- **`@` is Razor.** Inside `.cshtml` write `@@page`, `@@media`, `@@font-face`, `@@bottom-right`. In `.css` files write them normally.
- **Without `@model`, `Model` is dynamic and case-sensitive:** property names must match the JSON exactly. A missing property throws.
- **Dates in JSON are text** in a dynamic template: `@Model.Date.ToString("d")` fails. Use `@model SomeType`, or print the text as it is.
- **Paths:** `Order.css` is relative to the report; `/_Assets/logo.svg` starts at the reports folder.
- **Layouts and partials** by name (`Layout = "_Frame";`, `@await Html.PartialAsync("_Footer")`) so that tenants can replace them.
- **Page size and margins** belong in CSS `@page`; they win over code options.
- **JavaScript is off** and other websites are blocked unless the application allows them. Prefer CSS and server-side C#.
- **Table headers** repeat on each page from `<thead>`; rows are not split. Use `break-before: page` and `break-inside: avoid`.
- **Page numbers** come from CSS counters, not from the model.
- **Non-Latin text:** ship the font in `_Fonts/` and declare it with `@font-face`.

## Helpers
With `@inject AspNet.Core.ReportForge.ReportRazorHelper Report` (usually in `_ViewImports.cshtml`):
- `<img src="@Report.ImageBase64("_Assets/logo.png")">`
- `@Report.QrCode(Model.Url, size: 110)`

## Stored procedure sidecar
```json
{
  "storedProcedure": "dbo.usp_GetOrder",
  "parameters": { "OrderId": 1 },
  "resultSets": [ { "name": "Header", "singleRow": true }, { "name": "Lines" } ]
}
```
The sample JSON must have the same shape as the result sets (`Header` object, `Lines` array).

## Excel reports
A report ending in `.xlsx` is an Excel template, not Razor. Build it in Excel (or any tool) and put placeholders in cells:
- `{{Name}}`, `{{Customer.Address}}`, `{{.}}` (the item itself in a list of values). A placeholder must be the whole cell, or the cell is text with `{{...}}` parts: `Total for {{Name}}`.
- `{{Name:format}}` sets the number or date format of a cell, for example `{{Price:#,##0.00}}`.
- A list repeats a row: put `{{#Items}}` alone in column A of the row above the row to repeat, and `{{/Items}}` alone in column A of the row below it. The repeated row holds `{{Items.Name}}`, `{{Items.Qty}}` and so on. Its styles, formulas and conditional formats carry over. One level of lists only.
- Text from data is always text: a value beginning with `=` is not a formula. Formulas belong in the template. Dates arrive in JSON as ISO-8601 text (`2026-12-13`) and become real dates in a cell formatted as a date.
- The template is refused if it has macros, external links, embedded objects, form controls, data connections, pivot tables, slicers, or SVG/EMF/WMF images (use PNG or JPEG).
- The sample JSON must have a value for every placeholder and no member that nothing reads: verification binds strictly.
- To change a template through MCP (when the app has `AllowWrites`, `StudioAllowEditing` and Development): `read_excel_template` for the cells and `version`, `edit_excel_cells` to change them (placeholders are text such as `{{Customer}}`), then `render_excel` and `verify_reports`. `upload_excel_template` saves a whole workbook. If a write is refused, the message says why and nothing was changed.
- Use `render_excel` (a description of the workbook: sheets, sizes, first rows as text) instead of `render_html` and `render_pdf`. The workbook is not returned: download it from the studio to open it in Excel.

## Check your work
1. Keep the sample JSON in step with the template, including empty lists and long values.
2. Run the project's report verification test (`ReportVerifier.VerifyAsync`) if there is one.
3. For a Razor report, look at the PDF itself, in the preview studio (`/report-studio`) or through the MCP tools. The HTML preview shows no page breaks.

Templates are executable C#. Write only report presentation in them: no file, network or database access.
