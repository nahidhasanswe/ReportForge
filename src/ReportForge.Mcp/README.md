# AspNet.Core.ReportForge.Mcp

An MCP endpoint for development, so an AI coding assistant can render and check your reports while it works on them.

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
| `verify_reports` | Renders everything and lists errors and missing files |

`render_html` and `render_pdf` take `report`, and optionally `json` (default: the sample) and `tenant`.
No tool writes files; the assistant edits them itself. Pages are returned as text, not pictures.

## Security
It answers only in Development and only to this machine; there is no setting to open it further.
**There is no sign-in:** any program or user on the machine can use it and render reports with data they choose.
Requests carrying proxy headers are refused, but behind a proxy that adds none every request looks local, so never run Development mode on a shared or
public server. If your application has its own MCP server, these tools are listed there too but refuse to run.

## Licence
MIT. Copyright (c) 2026 Nahid Hasan.
