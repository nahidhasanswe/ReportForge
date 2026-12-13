using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Excel.Tests;

/// <summary>Signs in whoever the X-User header names.</summary>
internal sealed class HeaderSignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var user = Request.Headers["X-User"].ToString();
        if (user.Length == 0) return Task.FromResult(AuthenticateResult.NoResult());
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user)], "Header"));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, "Header")));
    }
}

internal sealed class FakePdf : IPdfConverter
{
    public Task<byte[]> ConvertAsync(PdfConversionRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult("%PDF-fake"u8.ToArray());

    public async Task ConvertToStreamAsync(PdfConversionRequest request, Stream destination, CancellationToken cancellationToken = default) =>
        await destination.WriteAsync(await ConvertAsync(request, cancellationToken), cancellationToken);
}

/// <summary>An application with the queue, the Excel package and a Razor report, served over HTTP.</summary>
internal sealed class ExcelQueueApp : IAsyncDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("reportforge-excel-queue-");
    private WebApplication _app = null!;
    public HttpClient Client { get; private set; } = null!;
    public IReportQueue Queue => _app.Services.GetRequiredService<IReportQueue>();

    public static async Task<ExcelQueueApp> StartAsync(bool withExcel = true, Action<ReportQueueOptions>? configure = null)
    {
        var host = new ExcelQueueApp();
        var reports = Directory.CreateDirectory(Path.Combine(host._folder.FullName, "Reports"));
        File.WriteAllText(Path.Combine(reports.FullName, "Hello.cshtml"), "<h1>Hello</h1>");
        File.WriteAllBytes(Path.Combine(reports.FullName, "Orders.xlsx"), Templates.Table());
        File.WriteAllBytes(Path.Combine(reports.FullName, "Strict.xlsx"), Templates.Sheet(ws => ws.Cell("A1").Value = "{{Name}}"));

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ExcelQueueApp).Assembly.GetName().Name,
            ContentRootPath = host._folder.FullName,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("Header").AddScheme<AuthenticationSchemeOptions, HeaderSignIn>("Header", null);
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IPdfConverter, FakePdf>();
        var forge = builder.Services.AddReportForge();
        if (withExcel) forge.AddExcelReports();
        forge.AddBackgroundReportQueue(configure);

        var app = host._app = builder.Build();
        app.MapReportQueueEndpoints("/api/reports", (http, request) => ValueTask.FromResult<PdfRenderOptions?>(
            request.Report == "Strict.xlsx" ? new PdfRenderOptions { JsonBinding = JsonModelBinding.Exact } : new PdfRenderOptions()));
        await app.StartAsync();
        var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        host.Client = new HttpClient { BaseAddress = new Uri($"{url}/api/reports/") };
        return host;
    }

    public async Task<string> EnqueueAsync(string report, object model, string user = "alice")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "enqueue") { Content = JsonContent.Create(new { report, model }, options: JsonSerializerOptions.Default) };
        request.Headers.Add("X-User", user);
        var response = await Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetString()!;
    }

    public async Task<ReportJob> FinishedAsync(string id)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        ReportJob? last = null;
        await foreach (var job in Queue.WatchAsync(id, timeout.Token)) last = job;
        return Assert.IsType<ReportJob>(last);
    }

    public Task<HttpResponseMessage> GetAsync(string path, string user = "alice")
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-User", user);
        return Client.SendAsync(request);
    }

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        await _app.DisposeAsync();
        try { _folder.Delete(recursive: true); } catch (IOException) { }
    }
}

public sealed class QueueTests
{
    private static readonly object Order = new
    {
        Customer = "Ada", Date = "2026-01-05",
        Items = new[] { new { Name = "Pen", Qty = 3, Price = 1.5 }, new { Name = "Ink", Qty = 1, Price = 9.25 } },
    };

    [Fact]
    public async Task An_Excel_report_is_queued_followed_and_downloaded_as_a_workbook()
    {
        await using var app = await ExcelQueueApp.StartAsync();

        var id = await app.EnqueueAsync("Orders.xlsx", Order);
        var job = await app.FinishedAsync(id);

        Assert.Equal(ReportJobState.Completed, job.State);
        Assert.Equal(ReportFormat.Excel, job.Format);
        var status = await (await app.GetAsync($"jobs/{id}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("excel", status.GetProperty("format").GetString());

        var download = await app.GetAsync($"jobs/{id}/download");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(ReportFormats.ExcelContentType, download.Content.Headers.ContentType!.MediaType);
        Assert.Equal("Orders.xlsx", download.Content.Headers.ContentDisposition!.FileNameStar ?? download.Content.Headers.ContentDisposition.FileName);
        var bytes = await download.Content.ReadAsByteArrayAsync();
        Assert.Equal(job.Size, bytes.Length);
        using var wb = new XLWorkbook(new MemoryStream(bytes));
        var ws = wb.Worksheet("S");
        Assert.Equal("Report for Ada", ws.Cell("A1").GetString());
        Assert.Equal("Pen", ws.Cell("A5").GetString());
        Assert.Equal("Ink", ws.Cell("A6").GetString());
    }

    [Fact]
    public async Task Pdf_and_Excel_jobs_share_the_queue_and_each_downloads_as_its_own_kind()
    {
        await using var app = await ExcelQueueApp.StartAsync();

        var pdf = await app.EnqueueAsync("Hello.cshtml", new { });
        var xlsx = await app.EnqueueAsync("Orders.xlsx", Order);
        var pdfJob = await app.FinishedAsync(pdf);
        var xlsxJob = await app.FinishedAsync(xlsx);

        Assert.Equal((ReportFormat.Pdf, ReportFormat.Excel), (pdfJob.Format, xlsxJob.Format));
        var pdfDownload = await app.GetAsync($"jobs/{pdf}/download");
        var xlsxDownload = await app.GetAsync($"jobs/{xlsx}/download");
        Assert.Equal("application/pdf", pdfDownload.Content.Headers.ContentType!.MediaType);
        Assert.Equal("%PDF-fake", await pdfDownload.Content.ReadAsStringAsync());
        Assert.Equal(ReportFormats.ExcelContentType, xlsxDownload.Content.Headers.ContentType!.MediaType);
        Assert.Equal((byte)'P', (await xlsxDownload.Content.ReadAsByteArrayAsync())[0]);      // a zip: "PK"
    }

    [Fact]
    public async Task Another_user_cannot_see_or_download_an_Excel_job()
    {
        await using var app = await ExcelQueueApp.StartAsync();
        var id = await app.EnqueueAsync("Orders.xlsx", Order);
        await app.FinishedAsync(id);

        Assert.Equal(HttpStatusCode.NotFound, (await app.GetAsync($"jobs/{id}", "mallory")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.GetAsync($"jobs/{id}/download", "mallory")).StatusCode);
    }

    [Fact]
    public async Task An_Excel_job_that_fails_reports_failure_without_revealing_why()
    {
        await using var app = await ExcelQueueApp.StartAsync();

        var id = await app.EnqueueAsync("Strict.xlsx", new { Name = "x", Surplus = 1 });    // Exact: nothing reads Surplus
        var job = await app.FinishedAsync(id);

        Assert.Equal(ReportJobState.Failed, job.State);
        Assert.False(string.IsNullOrEmpty(job.Error));
        var body = await (await app.GetAsync($"jobs/{id}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Surplus", body);
        Assert.Equal(HttpStatusCode.Conflict, (await app.GetAsync($"jobs/{id}/download")).StatusCode);
    }

    [Fact]
    public async Task An_Excel_job_is_given_its_own_timeout()
    {
        await using var app = await ExcelQueueApp.StartAsync(configure: o => { o.ExcelTimeout = TimeSpan.FromTicks(1); });

        var id = await app.EnqueueAsync("Orders.xlsx", Order);
        var job = await app.FinishedAsync(id);

        Assert.Equal(ReportJobState.Failed, job.State);                   // PdfTimeout is five minutes: only ExcelTimeout can have stopped it
    }

    [Fact]
    public async Task A_model_object_is_rendered_like_JSON_for_an_Excel_job()
    {
        await using var app = await ExcelQueueApp.StartAsync();

        var job = await app.Queue.EnqueueAsync(new ReportJobSubmission("Orders.xlsx")
        {
            Format = ReportFormat.Excel,
            Model = new Order("Grace", new DateTime(2026, 2, 3), [new Line("Cable", 2, 4m)]),
        });
        var done = await app.FinishedAsync(job.Id);

        Assert.Equal(ReportJobState.Completed, done.State);
        await using var stream = (await app.Queue.OpenResultAsync(job.Id))!;
        using var wb = new XLWorkbook(stream);
        Assert.Equal("Report for Grace", wb.Worksheet("S").Cell("A1").GetString());
    }

    [Fact]
    public async Task Only_PDF_and_Excel_can_be_queued_and_Excel_needs_its_package()
    {
        await using var without = await ExcelQueueApp.StartAsync(withExcel: false);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            without.Queue.EnqueueAsync(new ReportJobSubmission("Hello.cshtml") { Format = ReportFormat.Html }));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            without.Queue.EnqueueAsync(new ReportJobSubmission("Orders.xlsx") { Format = ReportFormat.Excel }));
    }

    [Fact]
    public void A_job_and_a_submission_are_PDF_unless_said_otherwise()
    {
        Assert.Equal(ReportFormat.Pdf, new ReportJobSubmission("A.cshtml").Format);
        Assert.Equal(ReportFormat.Pdf, new ReportJob("id", "A.cshtml", null, ReportJobState.Queued, DateTimeOffset.UtcNow).Format);
    }

    [Fact]
    public void The_Excel_timeout_must_be_positive()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddReportForge().AddBackgroundReportQueue(o => o.ExcelTimeout = TimeSpan.Zero);
        using var provider = services.BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<ReportQueueOptions>>().Value);
    }
}
