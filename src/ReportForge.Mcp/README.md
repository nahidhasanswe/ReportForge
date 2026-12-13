<p align="center">
  <img src="https://raw.githubusercontent.com/nahidhasanswe/ReportForge/develop/assets/logo/logo-mark-512.png" alt="ReportForge" width="96">
</p>

# AspNet.Core.ReportForge.Mcp

> **Beta.** `0.1.0-beta.2` is a pre-release: the API can still change before 1.0. Install with `--prerelease`, for example
> `dotnet add package AspNet.Core.ReportForge.Mcp --prerelease`.

An MCP endpoint for development, so an AI coding assistant can render and check your reports while it works on them. With a switch you turn on, it can also read, edit and upload Excel templates, which are zip files an assistant cannot change as text.

## Install

    dotnet add package AspNet.Core.ReportForge.Mcp
    dotnet add package AspNet.Core.ReportForge.Playwright

## Set up
```csharp
using AspNet.Core.ReportForge;

var reportForge = builder.Services.AddReportForge().AddPlaywrightPdfConverter();
if (builder.Environment.IsDevelopment()) reportForge.AddReportForgeMcp();

var app = builder.Build();
if (app.Environment.IsDevelopment()) app.MapReportForgeMcp();   // /report-mcp
```

Excel reports need `AddExcelReports()` from `AspNet.Core.ReportForge.Excel`. To let an assistant change Excel templates, add three things, all in Development:

```csharp
var reportForge = builder.Services.AddReportForge(o => o.StudioAllowEditing = builder.Environment.IsDevelopment())
    .AddPlaywrightPdfConverter().AddExcelReports();
if (builder.Environment.IsDevelopment()) reportForge.AddReportForgeMcp(o => o.AllowWrites = true);
```

## Connect an assistant
The endpoint speaks Streamable HTTP. With your application running, for Claude Code:

    claude mcp add --transport http reportforge http://localhost:5000/report-mcp

Use your application's port. Other assistants take the same address in their MCP settings. For better results,
also give the assistant the writing guide: `dotnet msbuild -t:ReportForgeAddSkill`.

## Tools

| Tool | Does |
| :--- | :--- |
| `list_reports` | Reports, layouts and sample files |
| `render_html` | HTML of a report, to find template errors |
| `render_pdf` | Page count, each page's size and text, to check page breaks |
| `render_excel` | Describes an Excel report's workbook as text: sheets, sizes, merged ranges, formulas and the first rows |
| `verify_reports` | Renders everything and lists errors and missing files (Excel reports are checked strictly) |
| `read_excel_template` | An Excel template as it is on disk: its cells, placeholder count and `version` |
| `edit_excel_cells` | Changes cells of an Excel template (needs writes switched on) |
| `upload_excel_template` | Saves an `.xlsx` as a new Excel template, or replaces one (needs writes switched on) |

`render_html`, `render_pdf` and `render_excel` take `report`, and optionally `json` (default: the sample) and `tenant`.
Pages are returned as text, not pictures. Except for the two Excel tools below, no tool writes files; the assistant edits them itself.

### Changing Excel templates

A `.xlsx` file is a zip, so an assistant cannot edit it as text. Three tools cover it:

| Tool | Does |
| :--- | :--- |
| `read_excel_template` | Sheets, cells with content (text or formula), placeholder count, and the `version` to give back. Read-only. |
| `edit_excel_cells` | Sets `value` (text, kept as text even if it starts with `=`), sets a `formula`, or `clear`s cells, up to 200 edits. Needs the `version`. |
| `upload_excel_template` | Saves a workbook (`contentBase64`) as a new template, or over one when given its `version`. |

The two writing tools are off unless **all three** are true: `AddReportForgeMcp(o => o.AllowWrites = true)`, `StudioAllowEditing = true`, and the
Development environment. `AllowOutsideDevelopment` never turns them on, and a signed-in user with a tenant cannot use them (templates are shared).
A write is saved only if the result passes the same checks as an upload in the studio (no macros, links to other files or embedded objects; placeholders parse),
and a file that changed since it was read is never overwritten. Formulas that refer outside the workbook or call `WEBSERVICE`, `HYPERLINK`, `CALL`, `EXEC`, `RTD` and similar are refused.
Names starting with `_` or `.` are not reports and are refused. Saving rewrites the workbook, so parts the engine cannot keep are dropped, as in every render.
Each write is logged with who made it.

## Security
By default it answers only in Development and only to this machine. **There is no sign-in in that mode:** any program or user on the machine can use it and render reports with data they choose.

### Tools that write
`edit_excel_cells` and `upload_excel_template` write into your reports folder, so they are off unless all of these are true: `AllowWrites`, `StudioAllowEditing`
and the Development environment. `AllowOutsideDevelopment` never turns them on. There is no sign-in in Development mode, so **anyone on the machine who can reach
the endpoint can then replace your Excel templates**: leave `AllowWrites` off unless you want that. Writes are not undoable; keep templates in source control.

### Outside Development
To serve it elsewhere, opt in and guard it with an authorization policy:

```csharp
reportForge.AddReportForgeMcp(o => o.AllowOutsideDevelopment = true);
app.MapReportForgeMcp().RequireReportForge(ReportForgeSurface.Mcp);   // or .RequireAuthorization("your-policy")
```

Startup fails if the endpoint has no authorization policy. The `Mcp` policy from `AspNet.Core.ReportForge.Authentication`
accepts an API key or bearer token, never a cookie. Outside Development requests must also arrive over HTTPS and must
not be cross-site. The remaining rules below still apply.
Requests carrying proxy headers (`X-Forwarded-*`, `Forwarded`, `Via`, `X-Real-IP`, `X-Original-*` except
`X-Original-For`) are refused by design, even from a correctly configured local proxy, so a caller cannot vouch for
itself: reach the endpoint directly on `localhost`, not through a proxy. Requests from a browser page of another site
(`Sec-Fetch-Site` not `same-origin`/`none`, or a foreign `Origin`) are refused too, whatever CORS policy the application
has. Behind a proxy that adds no headers every request looks local, so never run Development mode on a shared or
public server. If your application has its own MCP server, these tools are listed there too but refuse to run.

## Licence
MIT. Copyright (c) 2026 Nahid Hasan.
