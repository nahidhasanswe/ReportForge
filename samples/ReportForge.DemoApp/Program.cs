using ReportForge;
using ReportForge.DemoApp;

// One-off setup: dotnet run -- install-browser
if (args is ["install-browser"]) return ReportForgeBrowser.Install();

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddReportForge(options => options.ReportsDirectory = "Reports");

var app = builder.Build();

// Each report rendered with its sample JSON, as HTML or PDF.
var reports = new Dictionary<string, string>
{
    ["invoice"] = "Invoice/Invoice",
    ["ticket"] = "Ticket/EventTicket",
};
foreach (var (route, report) in reports)
{
    app.MapGet($"/{route}", async (IReportEngine engine, IWebHostEnvironment env, CancellationToken ct) =>
        Results.Content(await engine.RenderHtmlFromJsonAsync($"{report}.cshtml", await Sample(env, report, ct), ct), "text/html"));

    app.MapGet($"/{route}.pdf", async (IReportEngine engine, IWebHostEnvironment env, CancellationToken ct) =>
        Results.File(await engine.RenderPdfFromJsonAsync($"{report}.cshtml", await Sample(env, report, ct), cancellationToken: ct),
            "application/pdf"));
}

// A typed model posted by the caller.
app.MapPost("/invoice.pdf", async (InvoiceDto model, IReportEngine engine, CancellationToken ct) =>
    Results.File(await engine.RenderPdfAsync("Invoice/Invoice.cshtml", model, cancellationToken: ct),
        "application/pdf", $"{model.Number}.pdf"));

app.Run();
return 0;

static Task<string> Sample(IWebHostEnvironment env, string report, CancellationToken ct) =>
    File.ReadAllTextAsync(Path.Combine(env.ContentRootPath, "Reports", report + ".sample.json"), ct);
