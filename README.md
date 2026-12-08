# ReportForge

Renders Razor report templates from a folder. Status: Phase 1 (HTML rendering). PDF output is Phase 2.

```csharp
builder.Services.AddReportForge(o => o.ReportsDirectory = "Reports");

string html = await engine.RenderHtmlAsync("Invoice/Invoice.cshtml", model);
string same = await engine.RenderHtmlFromJsonAsync("Invoice/Invoice.cshtml", json);
```

**Templates are executable C#. Only trusted developers may write to the reports directory.**

## Templates
- A template with `@model T` gets a `T`; without it, `Model` is dynamic.
- Layouts and partials can be named (`_Layouts/`, `_Partials/`, or the report's own folder) or given as a relative path.
- A report cannot use the host application's own `Views/Shared` partials by name.

## Run
    dotnet test
    dotnet run --project samples/ReportForge.DemoApp   # then open /invoice or /ticket

Stylesheets and images do not load in the browser yet; asset serving arrives with Phases 2 and 4.

See `ReportForge_Solution_Plan.md` for the roadmap.
