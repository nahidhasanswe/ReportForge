using Microsoft.EntityFrameworkCore;
using AspNet.Core.ReportForge;
using AspNet.Core.ReportForge.DemoApp;
using AspNet.Core.ReportForge.DemoApp.Components;
using AspNet.Core.ReportForge.DemoApp.Data;
using AspNet.Core.ReportForge.Testing;

// One-off setup: dotnet run -- install-browser [--with-deps]   (--with-deps: Linux, as root)
if (args is ["install-browser", ..]) return ReportForgeBrowser.Install(args.Contains("--with-deps"));

var builder = WebApplication.CreateBuilder(args);
var reportForge = builder.Services.AddReportForge(options =>
{
    options.ReportsDirectory = "Reports";
    // Lets the studio change templates. Only honoured in Development: templates are executable C#.
    options.StudioAllowEditing = builder.Environment.IsDevelopment();
    // ...and the .razor components too. Run with "dotnet watch" to see those changes without restarting.
    options.StudioComponentsDirectory = "Components";
})
// A compiled component, rendered and listed like the .cshtml templates.
.AddRazorReport<MonthlySummaryReport>("Monthly/Summary.razor")
// Reports produced in the background; PDFs are kept for an hour under App_Data/.
.AddBackgroundReportQueue();

// PDFs from the in-process Chromium, or from a Gotenberg server when one is named:
//   Gotenberg__Url=http://127.0.0.1:13000 dotnet run
if (builder.Configuration["Gotenberg:Url"] is { Length: > 0 } gotenberg) reportForge.AddGotenbergPdfConverter(gotenberg, o =>
{
    o.Username = builder.Configuration["Gotenberg:Username"];
    o.Password = builder.Configuration["Gotenberg:Password"];
});
else reportForge.AddPlaywrightPdfConverter();

// Optional: with a connection string (after running Data/setup.sql) the Sales report can read from SQL Server.
//   ConnectionStrings__ReportForge="Server=...;Database=ReportForgeDemo;..." dotnet run
var connectionString = builder.Configuration.GetConnectionString("ReportForge");
if (connectionString is not null)
{
    builder.Services.AddDbContext<DemoDb>(o => o.UseSqlServer(connectionString));
    builder.Services.AddReportForgeEfCore<DemoDb>(allowSpExecutionInPreview: builder.Environment.IsDevelopment());
}

// Lets an AI coding assistant list, render and check the reports while you develop.
if (builder.Environment.IsDevelopment()) reportForge.AddReportForgeMcp();

var app = builder.Build();

// dotnet run -- verify : renders every report with its sample data, for example in CI.
if (args is ["verify", ..])
{
    var result = await ReportVerifier.VerifyAsync(app.Services);
    Console.WriteLine(result);
    await app.DisposeAsync();
    return result.Succeeded ? 0 : 1;
}

// http://localhost:5199/report-mcp (Development and this machine only)
if (app.Environment.IsDevelopment()) app.MapReportForgeMcp();

// http://localhost:5199/report-studio
// Outside Development, map it only with a policy: app.MapReportForgeStudio().RequireAuthorization("Admins");
if (app.Environment.IsDevelopment()) app.MapReportForgeStudio();

// Each report rendered with its sample JSON, as HTML or PDF. Try ?tenant=acme or ?watermark=DRAFT.
// A real application takes the tenant from the signed-in user, never from the address.
var reports = new Dictionary<string, string>
{
    ["invoice"] = "Invoice/Invoice.cshtml",
    ["ticket"] = "Ticket/EventTicket.cshtml",
    ["receipt"] = "Receipt/Receipt.cshtml",
    ["summary"] = "Monthly/Summary.razor",
    ["sales"] = "Sales/RegionSales.cshtml",
};
foreach (var (route, report) in reports)
{
    app.MapGet($"/{route}", async (string? tenant, string? watermark, IReportEngine engine, IWebHostEnvironment env,
        CancellationToken ct) => Results.Content(await engine.RenderHtmlFromJsonAsync(report,
            await Sample(env, report, ct), new RenderOptions { Tenant = tenant, Watermark = watermark, InlineLocalAssets = true },
            ct), "text/html; charset=utf-8"));

    app.MapGet($"/{route}.pdf", async (string? tenant, string? watermark, IReportEngine engine, IWebHostEnvironment env,
        CancellationToken ct) => Results.File(await engine.RenderPdfFromJsonAsync(report,
            await Sample(env, report, ct), new PdfRenderOptions { Tenant = tenant, Watermark = watermark }, ct),
            "application/pdf"));
}

// Whatever is in the folder right now, including files added after startup.
app.MapGet("/reports", (IReportCatalog catalog) => catalog.GetReports());

app.MapGet("/render.pdf", async (string report, IReportCatalog catalog, IReportEngine engine, IWebHostEnvironment env,
    CancellationToken ct) =>
{
    if (catalog.GetReports().FirstOrDefault(r => r.RelativePath == report) is not { } found) return Results.NotFound();

    var json = found.SampleJsonPath is { } sample
        ? await File.ReadAllTextAsync(Path.Combine(env.ContentRootPath, "Reports", sample), ct)
        : "{}";
    return Results.File(await engine.RenderPdfFromJsonAsync(found.RelativePath, json, cancellationToken: ct), "application/pdf");
});

// Several reports in one PDF.
app.MapGet("/bundle.pdf", async (IReportEngine engine, IWebHostEnvironment env, CancellationToken ct) =>
{
    var parts = new List<ReportPart>();
    foreach (var report in reports.Values)
        parts.Add(new ReportPart(report) { Json = await Sample(env, report, ct) });
    return Results.File(await engine.RenderMergedPdfAsync(parts, ct), "application/pdf");
});

// Written to the response as it is read, without first building a byte array.
app.MapGet("/invoice-stream.pdf", async (IReportEngine engine, IWebHostEnvironment env, CancellationToken ct) =>
{
    var json = await Sample(env, reports["invoice"], ct);
    return Results.Stream(
        body => engine.RenderPdfFromJsonToStreamAsync("Invoice/Invoice.cshtml", json, body, cancellationToken: ct),
        "application/pdf");
});

// Data straight from the stored procedure named in RegionSales.sp.json.
if (connectionString is not null)
    app.MapGet("/sales-live.pdf", async (int? year, IReportEngine engine, IStoredProcedureExecutor procedures,
        CancellationToken ct) => Results.File(await engine.RenderPdfFromSpAsync(
            procedures, "Sales/RegionSales.cshtml", new { Year = year ?? DateTime.Today.Year }, cancellationToken: ct),
            "application/pdf"));

// Background rendering, driven from server code. For HTTP access by signed-in users there is
// app.MapReportQueueEndpoints("/api/reports", authorize); this demo has no sign-in, so it does not use it.
if (app.Environment.IsDevelopment())
{
    app.MapGet("/queue/{name}", async (string name, IReportQueue queue, IWebHostEnvironment env, CancellationToken ct) =>
    {
        if (!reports.TryGetValue(name, out var report)) return Results.NotFound();
        var job = await queue.EnqueueAsync(new ReportJobSubmission(report) { Json = await Sample(env, report, ct) }, ct);
        return Results.Redirect($"/queue/jobs/{job.Id}");
    });
    app.MapGet("/queue/jobs/{id}", async (string id, IReportQueue queue, CancellationToken ct) =>
        await queue.FindAsync(id, ct) is { } job
            ? Results.Json(new { state = job.State.ToString(), job.Size, job.Error, download = $"/queue/jobs/{job.Id}/pdf" })
            : Results.NotFound());
    app.MapGet("/queue/jobs/{id}/pdf", async (string id, IReportQueue queue, CancellationToken ct) =>
        await queue.OpenResultAsync(id, ct) is { } pdf ? Results.File(pdf, "application/pdf") : Results.NotFound());
}

// A typed model posted by the caller.
app.MapPost("/invoice.pdf", async (InvoiceDto model, IReportEngine engine, CancellationToken ct) =>
    Results.File(await engine.RenderPdfAsync("Invoice/Invoice.cshtml", model, cancellationToken: ct),
        "application/pdf", $"{model.Number}.pdf"));

app.Run();
return 0;

static Task<string> Sample(IWebHostEnvironment env, string report, CancellationToken ct) =>
    File.ReadAllTextAsync(Path.Combine(env.ContentRootPath, "Reports", Path.ChangeExtension(report, ".sample.json")), ct);
