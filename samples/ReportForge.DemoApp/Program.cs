using ReportForge;
using ReportForge.DemoApp;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddReportForge(options => options.ReportsDirectory = "Reports");

var app = builder.Build();

// Renders each report with its sample JSON.
app.MapGet("/invoice", (IReportEngine engine, IWebHostEnvironment env, CancellationToken ct) =>
    RenderSample(engine, env, "Invoice/Invoice", ct));
app.MapGet("/ticket", (IReportEngine engine, IWebHostEnvironment env, CancellationToken ct) =>
    RenderSample(engine, env, "Ticket/EventTicket", ct));

// Renders a typed model posted by the caller.
app.MapPost("/invoice", async (InvoiceDto model, IReportEngine engine, CancellationToken ct) =>
    Results.Content(await engine.RenderHtmlAsync("Invoice/Invoice.cshtml", model, ct), "text/html"));

app.Run();

static async Task<IResult> RenderSample(IReportEngine engine, IWebHostEnvironment env, string report, CancellationToken ct)
{
    var json = await File.ReadAllTextAsync(Path.Combine(env.ContentRootPath, "Reports", report + ".sample.json"), ct);
    return Results.Content(await engine.RenderHtmlFromJsonAsync(report + ".cshtml", json, ct), "text/html");
}
