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

## Check your work
1. Keep the sample JSON in step with the template, including empty lists and long values.
2. Run the project's report verification test (`ReportVerifier.VerifyAsync`) if there is one.
3. Look at the PDF itself, in the preview studio (`/report-studio`) or through the MCP tools. The HTML preview shows no page breaks.

Templates are executable C#. Write only report presentation in them: no file, network or database access.
