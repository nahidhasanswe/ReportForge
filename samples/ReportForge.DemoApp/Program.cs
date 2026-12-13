using Microsoft.EntityFrameworkCore;
using AspNet.Core.ReportForge;
using AspNet.Core.ReportForge.DemoApp;
using AspNet.Core.ReportForge.DemoApp.Components;
using AspNet.Core.ReportForge.DemoApp.Data;
using AspNet.Core.ReportForge.Authentication;
using AspNet.Core.ReportForge.Testing;
using Microsoft.AspNetCore.Http;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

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
// Excel templates (.xlsx) in the same Reports directory, filled from the same kind of sample JSON.
.AddExcelReports()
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

// Sign-in is on when Auth:ApiKey is set (appsettings.json has a demo key); remove it and "dotnet run" in Development works without sign-in. Or set it per run:
//   Auth__ApiKey=demo-key dotnet run
// Optional, each only when its settings are present:
//   Auth__Basic__User / Auth__Basic__Password                        username and password (studio dialog, queue)
//   Auth__Jwt__Authority / Auth__Jwt__Audience                       bearer tokens (studio dialog, queue, MCP)
//   Auth__Oidc__Authority / ClientId / ClientSecret                  OpenID Connect
var auth = builder.Configuration.GetSection("Auth");
var secured = auth["ApiKey"] is { Length: > 0 };
if (secured)
{
    var schemes = builder.Services.AddReportForgeAuthentication()
        // Keys are stored hashed. The name becomes the user id ("apikey:demo"), the roles and tenant come along.
        .AddApiKey(k => k.Keys.Add(new ApiKeyEntry
        {
            Name = "demo", Key = ApiKeyHasher.Hash(auth["ApiKey"]!), Tenant = auth["Tenant"], Roles = ["reports", "admin"],
        }))
        // The studio exchanges a token, key or password for this cookie (api/session).
        .AddCookie(o => o.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always);

    if (auth["Basic:User"] is { Length: > 0 } user && auth["Basic:Password"] is { Length: > 0 } password)
        schemes.AddBasic(new StaticBasicCredentialValidator().Add(user, password, "reports", "admin"));

    if (auth["Jwt:Authority"] is { Length: > 0 } authority && auth["Jwt:Audience"] is { Length: > 0 } audience)
        schemes.AddJwtBearer(o => { o.Authority = authority; o.Audience = audience; });

    if (auth["Oidc:Authority"] is { Length: > 0 } oidc && auth["Oidc:ClientId"] is { Length: > 0 } clientId)
        schemes.AddOpenIdConnect(o =>
        {
            o.Authority = oidc;
            o.ClientId = clientId;
            o.ClientSecret = auth["Oidc:ClientSecret"];
            o.ResponseType = "code";
        });

    // Studio, Queue, Mcp and Admin policies.
    schemes.UseDefaultPolicies();
}

// Lets an AI coding assistant list, render and check the reports while you develop. With sign-in on, it is also
// available outside Development, behind the Mcp policy (API key or bearer token, never a cookie).
if (builder.Environment.IsDevelopment() || secured)
    reportForge.AddReportForgeMcp(o => o.AllowOutsideDevelopment = secured);

// Sign-in guesses: at most 10 credential attempts a minute from one address. Reads of the session are not limited.
builder.Services.AddRateLimiter(limits =>
{
    limits.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    limits.AddPolicy("studio-sign-in", http => HttpMethods.IsPost(http.Request.Method)
        ? RateLimitPartition.GetFixedWindowLimiter(http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) })
        : RateLimitPartition.GetNoLimiter("reads"));
});

var app = builder.Build();

// dotnet run -- verify : renders every report with its sample data, for example in CI.
if (args is ["verify", ..])
{
    var result = await ReportVerifier.VerifyAsync(app.Services);
    Console.WriteLine(result);
    await app.DisposeAsync();
    return result.Succeeded ? 0 : 1;
}

// dotnet run -- export-excel <file> : writes the sales summary workbook, for opening in Excel or LibreOffice (CI does).
if (args is ["export-excel", var target])
{
    var json = await File.ReadAllTextAsync(Path.Combine(app.Environment.ContentRootPath, "Reports", "Sales", "SalesSummary.sample.json"));
    await File.WriteAllBytesAsync(target, await app.Services.GetRequiredService<IExcelReportEngine>()
        .RenderExcelFromJsonAsync("Sales/SalesSummary.xlsx", json));
    await app.DisposeAsync();
    return 0;
}

if (secured)
{
    app.UseRateLimiter();
    app.UseAuthentication();
    app.UseAuthorization();
    // api/session under the studio: sign in with a key, token or password, get a cookie.
    app.MapStudioSessionEndpoints().RequireRateLimiting("studio-sign-in");
}

// http://localhost:5199/report-mcp. Without sign-in: Development and this machine only.
// With it: any environment, for callers the Mcp policy accepts (send X-Api-Key or a bearer token).
if (secured) app.MapReportForgeMcp().RequireReportForge(ReportForgeSurface.Mcp);
else if (app.Environment.IsDevelopment()) app.MapReportForgeMcp();

// http://localhost:5199/report-studio
// Without sign-in it is mapped in Development only; with it, in any environment, behind the Studio policy.
if (secured) app.MapReportForgeStudio().RequireAuthorization(ReportForgePolicies.Studio);
else if (app.Environment.IsDevelopment()) app.MapReportForgeStudio();

// The report pages below: with sign-in on they need a signed-in studio user (the studio cookie, or a key or token).
var demo = secured ? app.MapGroup("").RequireAuthorization(ReportForgePolicies.Studio) : app.MapGroup("");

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
    demo.MapGet($"/{route}", async (string? tenant, string? watermark, IReportEngine engine, IWebHostEnvironment env,
        CancellationToken ct) => Results.Content(await engine.RenderHtmlFromJsonAsync(report,
            await Sample(env, report, ct), new RenderOptions { Tenant = tenant, Watermark = watermark, InlineLocalAssets = true },
            ct), "text/html; charset=utf-8"));

    demo.MapGet($"/{route}.pdf", async (string? tenant, string? watermark, IReportEngine engine, IWebHostEnvironment env,
        CancellationToken ct) => Results.File(await engine.RenderPdfFromJsonAsync(report,
            await Sample(env, report, ct), new PdfRenderOptions { Tenant = tenant, Watermark = watermark }, ct),
            "application/pdf"));
}

// Whatever is in the folder right now, including files added after startup.
demo.MapGet("/reports", (IReportCatalog catalog) => catalog.GetReports());

demo.MapGet("/render.pdf", async (string report, IReportCatalog catalog, IReportEngine engine, IWebHostEnvironment env,
    CancellationToken ct) =>
{
    if (catalog.GetReports().FirstOrDefault(r => r.RelativePath == report) is not { } found) return Results.NotFound();

    var json = found.SampleJsonPath is { } sample
        ? await File.ReadAllTextAsync(Path.Combine(env.ContentRootPath, "Reports", sample), ct)
        : "{}";
    return Results.File(await engine.RenderPdfFromJsonAsync(found.RelativePath, json, cancellationToken: ct), "application/pdf");
});

// Several reports in one PDF.
demo.MapGet("/bundle.pdf", async (IReportEngine engine, IWebHostEnvironment env, CancellationToken ct) =>
{
    var parts = new List<ReportPart>();
    foreach (var report in reports.Values)
        parts.Add(new ReportPart(report) { Json = await Sample(env, report, ct) });
    return Results.File(await engine.RenderMergedPdfAsync(parts, ct), "application/pdf");
});

// Written to the response as it is read, without first building a byte array.
demo.MapGet("/invoice-stream.pdf", async (IReportEngine engine, IWebHostEnvironment env, CancellationToken ct) =>
{
    var json = await Sample(env, reports["invoice"], ct);
    return Results.Stream(
        body => engine.RenderPdfFromJsonToStreamAsync("Invoice/Invoice.cshtml", json, body, cancellationToken: ct),
        "application/pdf");
});

// An Excel workbook from the same kind of sample data: /sales-summary.xlsx
demo.MapGet("/sales-summary.xlsx", async (IExcelReportEngine excel, IWebHostEnvironment env, CancellationToken ct) =>
{
    var json = await File.ReadAllTextAsync(Path.Combine(env.ContentRootPath, "Reports", "Sales", "SalesSummary.sample.json"), ct);
    return Results.File(await excel.RenderExcelFromJsonAsync("Sales/SalesSummary.xlsx", json, cancellationToken: ct),
        ReportFormats.ExcelContentType, "SalesSummary.xlsx");
});

// Data straight from the stored procedure named in RegionSales.sp.json.
if (connectionString is not null)
    demo.MapGet("/sales-live.pdf", async (int? year, IReportEngine engine, IStoredProcedureExecutor procedures,
        CancellationToken ct) => Results.File(await engine.RenderPdfFromSpAsync(
            procedures, "Sales/RegionSales.cshtml", new { Year = year ?? DateTime.Today.Year }, cancellationToken: ct),
            "application/pdf"));

// Background rendering over HTTP for signed-in users: POST /api/reports, GET /api/reports/jobs/{id}, and so on.
// The tenant comes from the user's claims, never from the request.
if (secured)
    app.MapReportQueueEndpoints("/api/reports", (http, request) =>
        ValueTask.FromResult<PdfRenderOptions?>(new PdfRenderOptions
        { Tenant = http.RequestServices.GetRequiredService<IReportUserAccessor>().Tenant }))
        .RequireReportForge(ReportForgeSurface.Queue);

// Background rendering, driven from server code. Unprotected, so Development only.
if (app.Environment.IsDevelopment())
{
    demo.MapGet("/queue/{name}", async (string name, IReportQueue queue, IWebHostEnvironment env, CancellationToken ct) =>
    {
        if (!reports.TryGetValue(name, out var report)) return Results.NotFound();
        var job = await queue.EnqueueAsync(new ReportJobSubmission(report) { Json = await Sample(env, report, ct) }, ct);
        return Results.Redirect($"/queue/jobs/{job.Id}");
    });
    demo.MapGet("/queue/jobs/{id}", async (string id, IReportQueue queue, CancellationToken ct) =>
        await queue.FindAsync(id, ct) is { } job
            ? Results.Json(new { state = job.State.ToString(), job.Size, job.Error, download = $"/queue/jobs/{job.Id}/pdf" })
            : Results.NotFound());
    demo.MapGet("/queue/jobs/{id}/pdf", async (string id, IReportQueue queue, CancellationToken ct) =>
        await queue.OpenResultAsync(id, ct) is { } pdf ? Results.File(pdf, "application/pdf") : Results.NotFound());
}

// A typed model posted by the caller.
demo.MapPost("/invoice.pdf", async (InvoiceDto model, IReportEngine engine, CancellationToken ct) =>
    Results.File(await engine.RenderPdfAsync("Invoice/Invoice.cshtml", model, cancellationToken: ct),
        "application/pdf", $"{model.Number}.pdf"));

app.Run();
return 0;

static Task<string> Sample(IWebHostEnvironment env, string report, CancellationToken ct) =>
    File.ReadAllTextAsync(Path.Combine(env.ContentRootPath, "Reports", Path.ChangeExtension(report, ".sample.json")), ct);
