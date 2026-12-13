using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class EngineFixesTests
{
    private static byte[] ExportTemplate() => Templates.Sheet(ws =>
    {
        ws.Cell("A1").Value = "Name";
        ws.Cell("A2").Value = "{{Name}}";
    }, "Export");

    private static async IAsyncEnumerable<object> Gated(Task gate, int after)
    {
        await gate;                                      // ignores cancellation, as a stuck source would
        for (var i = 0; i < after; i++) { await Task.Yield(); yield return new { Name = "n" + i }; }
    }

    [Theory]
    [InlineData(60 * 24 * 60)]      // 60 days: past what a timer can hold
    [InlineData(31)]                // minutes: past the 30 allowed
    public async Task A_timeout_over_the_limit_is_refused_without_taking_a_slot(int minutes)
    {
        await using var host = new ExcelHost(o => { o.MaxConcurrentRenders = 1; o.QueueWaitTimeout = TimeSpan.FromMilliseconds(200); });
        host.Write("R.xlsx", Templates.Table());

        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                host.Engine.RenderExcelAsync("R.xlsx", Templates.SampleOrder(), new ExcelRenderOptions { Timeout = TimeSpan.FromMinutes(minutes) }));

        Assert.NotEmpty(await host.Engine.RenderExcelAsync("R.xlsx", Templates.SampleOrder()));     // the only slot is still free
    }

    [Fact]
    public async Task The_longest_allowed_timeout_still_renders()
    {
        await using var host = new ExcelHost(o => o.MaxConcurrentRenders = 1);
        host.Write("R.xlsx", Templates.Table());

        Assert.NotEmpty(await host.Engine.RenderExcelAsync("R.xlsx", Templates.SampleOrder(), new ExcelRenderOptions { Timeout = TimeSpan.FromMinutes(30) }));
    }

    [Fact]
    public async Task An_export_that_times_out_while_its_source_is_stuck_leaves_the_destination_untouched_and_the_slot_comes_back()
    {
        await using var host = new ExcelHost(o => { o.MaxConcurrentRenders = 1; o.QueueWaitTimeout = TimeSpan.FromSeconds(30); });
        host.Write("Export.xlsx", ExportTemplate());
        File.WriteAllText(Path.Combine(host.Root, "Export.xlsx.meta.json"), """{ "mode": "stream" }""");
        var exporter = (IExcelExportEngine)host.Engine;
        var gate = new TaskCompletionSource();
        using var output = new MemoryStream();

        var error = await Assert.ThrowsAsync<ReportExcelException>(() =>
            exporter.ExportAsync("Export.xlsx", Gated(gate.Task, 200), output, new ExcelRenderOptions { Timeout = TimeSpan.FromMilliseconds(200) }));
        Assert.Contains("longer than", error.Message);

        gate.SetResult();                                // the writer now carries on after the caller was told
        using var again = new MemoryStream();
        async IAsyncEnumerable<object> One() { await Task.Yield(); yield return new { Name = "ok" }; }
        await exporter.ExportAsync("Export.xlsx", One(), again);      // waits for the slot, so the first work has really ended

        Assert.Equal(0, output.Length);
        Assert.True(again.Length > 0);
    }

    [Fact]
    public async Task An_export_of_a_template_that_is_not_streaming_fails_before_any_file_is_made_and_leaves_the_destination_alone()
    {
        await using var host = new ExcelHost();
        host.Write("Plain.xlsx", ExportTemplate());
        using var output = new MemoryStream();
        async IAsyncEnumerable<object> One() { await Task.Yield(); yield return new { Name = "x" }; }

        await Assert.ThrowsAsync<ReportTemplateException>(() => ((IExcelExportEngine)host.Engine).ExportAsync("Plain.xlsx", One(), output));
        await Assert.ThrowsAsync<ReportNotFoundException>(() => ((IExcelExportEngine)host.Engine).ExportAsync("Missing.xlsx", One(), output));

        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task The_queues_ExcelTimeout_must_be_positive_and_at_most_thirty_minutes()
    {
        static async Task<Exception?> Start(TimeSpan excel)
        {
            var folder = Directory.CreateTempSubdirectory("reportforge-excel-validate-");
            Directory.CreateDirectory(Path.Combine(folder.FullName, "Reports"));
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ApplicationName = typeof(EngineFixesTests).Assembly.GetName().Name, ContentRootPath = folder.FullName,
            });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddSingleton<IPdfConverter, FakePdf>();
            builder.Services.AddReportForge().AddExcelReports().AddBackgroundReportQueue(o => o.ExcelTimeout = excel);
            await using var app = builder.Build();
            try { return await Record.ExceptionAsync(() => app.StartAsync()); }
            finally { try { folder.Delete(recursive: true); } catch (IOException) { } }
        }

        Assert.IsType<OptionsValidationException>(await Start(TimeSpan.Zero));
        var tooLong = Assert.IsType<OptionsValidationException>(await Start(TimeSpan.FromMinutes(31)));
        Assert.Contains("30 minutes", tooLong.Message);
        Assert.Null(await Start(TimeSpan.FromMinutes(30)));
    }

    /// <summary>A queue application whose authorizer sets the given time limit on every request.</summary>
    private static async Task<(WebApplication App, HttpClient Client)> QueueAppAsync(TimeSpan? authorizerTimeout, DirectoryInfo folder)
    {
        var reports = Directory.CreateDirectory(Path.Combine(folder.FullName, "Reports"));
        File.WriteAllBytes(Path.Combine(reports.FullName, "Orders.xlsx"), Templates.Table());
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(EngineFixesTests).Assembly.GetName().Name, ContentRootPath = folder.FullName,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("Header").AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, HeaderSignIn>("Header", null);
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IPdfConverter, FakePdf>();
        builder.Services.AddReportForge().AddExcelReports().AddBackgroundReportQueue();
        var app = builder.Build();
        app.MapReportQueueEndpoints("/api/reports", (http, request) =>
            ValueTask.FromResult<PdfRenderOptions?>(new PdfRenderOptions { Timeout = authorizerTimeout }));
        await app.StartAsync();
        var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return (app, new HttpClient { BaseAddress = new Uri($"{url}/api/reports/") });
    }

    private static async Task<ReportJob> RunJobAsync(WebApplication app, HttpClient client)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "enqueue")
        {
            Content = JsonContent.Create(new { report = "Orders.xlsx", model = Templates.SampleOrder() }, options: JsonSerializerOptions.Default),
        };
        request.Headers.Add("X-User", "alice");
        var response = await client.SendAsync(request);
        Assert.Equal(System.Net.HttpStatusCode.Accepted, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetString()!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        ReportJob? last = null;
        await foreach (var job in app.Services.GetRequiredService<IReportQueue>().WatchAsync(id, timeout.Token)) last = job;
        return Assert.IsType<ReportJob>(last);
    }

    [Fact]
    public async Task The_time_limit_an_authorizer_sets_is_used_for_an_Excel_job()
    {
        // 31 minutes is refused by the engine, so a job that fails shows the authorizer's value reached it.
        var folder = Directory.CreateTempSubdirectory("reportforge-excel-timeout-");
        var (app, client) = await QueueAppAsync(TimeSpan.FromMinutes(31), folder);
        try
        {
            Assert.Equal(ReportJobState.Failed, (await RunJobAsync(app, client)).State);
        }
        finally
        {
            client.Dispose();
            await app.DisposeAsync();
            try { folder.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Without_an_authorizer_time_limit_an_Excel_job_uses_ExcelTimeout_not_PdfTimeout()
    {
        var folder = Directory.CreateTempSubdirectory("reportforge-excel-timeout-");
        var (app, client) = await QueueAppAsync(null, folder);
        try
        {
            Assert.Equal(ReportJobState.Completed, (await RunJobAsync(app, client)).State);
        }
        finally
        {
            client.Dispose();
            await app.DisposeAsync();
            try { folder.Delete(recursive: true); } catch (IOException) { }
        }
    }
}
