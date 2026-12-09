using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UglyToad.PdfPig;

namespace AspNet.Core.ReportForge.IntegrationTests;

/// <summary>Signs in whoever the X-User header names. For tests only.</summary>
internal sealed class HeaderAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var user = Request.Headers["X-User"].ToString();
        if (user.Length == 0) return Task.FromResult(AuthenticateResult.NoResult());
        var claims = user == "nameless" ? [] : new[] { new Claim(ClaimTypes.NameIdentifier, user) };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "Header"));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, "Header")));
    }
}

/// <summary>Holds conversions until released, so that queue states can be observed.</summary>
internal sealed class GatedConverter : IPdfConverter
{
    private readonly SemaphoreSlim _gate = new(0);
    public ConcurrentQueue<PdfConversionRequest> Requests { get; } = new();

    public void Release(int count = 1) => _gate.Release(count);

    public async Task<byte[]> ConvertAsync(PdfConversionRequest request, CancellationToken cancellationToken = default)
    {
        Requests.Enqueue(request);
        await _gate.WaitAsync(cancellationToken);
        if (request.Html.Contains("explode")) throw new ReportPdfException("secret-internal-detail");
        return "%PDF-fake"u8.ToArray();
    }

    public async Task ConvertToStreamAsync(PdfConversionRequest request, Stream destination, CancellationToken cancellationToken = default) =>
        await destination.WriteAsync(await ConvertAsync(request, cancellationToken), cancellationToken);
}

internal sealed class QueueApp : IAsyncDisposable
{
    private WebApplication _app = null!;
    private readonly bool _ownsFolder;

    private QueueApp(DirectoryInfo? folder)
    {
        _ownsFolder = folder is null;
        Folder = folder ?? Directory.CreateTempSubdirectory("reportforge-queue-");
    }

    public DirectoryInfo Folder { get; }
    public string Results => Path.Combine(Folder.FullName, "App_Data", "report-jobs");
    public GatedConverter Converter { get; } = new();
    public IReportQueue Queue => _app.Services.GetRequiredService<IReportQueue>();
    public IServiceProvider Services => _app.Services;
    public HttpClient Client { get; private set; } = null!;

    public static async Task<QueueApp> StartAsync(
        Action<ReportQueueOptions>? configure = null, bool realPdf = false,
        IReportJobStore? store = null, DirectoryInfo? folder = null)
    {
        var host = new QueueApp(folder);
        var reports = Directory.CreateDirectory(Path.Combine(host.Folder.FullName, "Reports", "_Layouts"));
        File.WriteAllText(Path.Combine(reports.FullName, "_L.cshtml"), "@RenderBody()");
        File.WriteAllText(Path.Combine(reports.Parent!.FullName, "Hello.cshtml"), "<h1>Hello @Model?.Name</h1>");
        File.WriteAllText(Path.Combine(reports.Parent!.FullName, "Secret.cshtml"), "<h1>secret</h1>");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(QueueApp).Assembly.GetName().Name,
            ContentRootPath = host.Folder.FullName,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("Header")
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("Header", null);
        builder.Services.AddAuthorization();
        if (store is not null) builder.Services.AddSingleton(store);
        var forge = builder.Services.AddReportForge();
        if (realPdf) forge.AddPlaywrightPdfConverter();
        else builder.Services.AddSingleton<IPdfConverter>(host.Converter);
        forge.AddBackgroundReportQueue(configure);

        var app = host._app = builder.Build();
        // Alice and Bob may print Hello; the server, not the caller, picks their settings.
        app.MapReportQueueEndpoints("/api/reports", (http, request) => ValueTask.FromResult(
            request.Report == "Hello.cshtml"
                ? new PdfRenderOptions { Watermark = $"for {http.User.FindFirstValue(ClaimTypes.NameIdentifier)}" }
                : null));
        await app.StartAsync();
        var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        host.Client = new HttpClient { BaseAddress = new Uri($"{url}/api/reports/") };
        return host;
    }

    public Task<HttpResponseMessage> Send(HttpMethod method, string path, string? user = "alice", HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        if (user is not null) request.Headers.Add("X-User", user);
        return Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    public Task<HttpResponseMessage> Enqueue(string report = "Hello.cshtml", string? user = "alice", object? model = null) =>
        Send(HttpMethod.Post, "enqueue", user, // Property names as written: dynamic templates are case-sensitive.
        JsonContent.Create(new { report, model = model ?? new { Name = "queue" } }, options: JsonSerializerOptions.Default));

    public async Task<string> EnqueueId(string user = "alice", object? model = null)
    {
        var response = await Enqueue(user: user, model: model);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetString()!;
    }

    public async Task<ReportJob> Finished(string id)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        ReportJob? last = null;
        await foreach (var job in Queue.WatchAsync(id, timeout.Token)) last = job;
        return Assert.IsType<ReportJob>(last);
    }

    public static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition());
    }

    public async Task StopAsync() => await _app.StopAsync();

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
        if (_ownsFolder) Folder.Delete(recursive: true);
    }
}

/// <summary>A job store that outlives the application, as a database would.</summary>
internal sealed class KeptStore : IReportJobStore
{
    private readonly ConcurrentDictionary<string, ReportJob> _jobs = new();
    public Task SaveAsync(ReportJob job, CancellationToken ct = default) { _jobs[job.Id] = job; return Task.CompletedTask; }
    public Task<ReportJob?> FindAsync(string id, CancellationToken ct = default) => Task.FromResult(_jobs.GetValueOrDefault(id));
    public Task<IReadOnlyList<ReportJob>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ReportJob>>([.. _jobs.Values]);
    public Task RemoveAsync(string id, CancellationToken ct = default) { _jobs.TryRemove(id, out _); return Task.CompletedTask; }
}

public sealed class QueueTests
{
    [Fact]
    public async Task A_report_is_queued_followed_and_downloaded()
    {
        await using var app = await QueueApp.StartAsync(realPdf: true);

        var accepted = await app.Enqueue();
        var id = (await accepted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetString()!;
        var events = await (await app.Send(HttpMethod.Get, $"jobs/{id}/events")).Content.ReadAsStringAsync();
        var status = await (await app.Send(HttpMethod.Get, $"jobs/{id}")).Content.ReadFromJsonAsync<JsonElement>();
        var download = await app.Send(HttpMethod.Get, $"jobs/{id}/download");
        var pdf = await download.Content.ReadAsByteArrayAsync();

        Assert.Equal($"/api/reports/jobs/{id}", accepted.Headers.Location!.OriginalString);
        Assert.Contains("event: status", events);
        Assert.Contains("\"status\":\"completed\"", events);
        Assert.Equal("completed", status.GetProperty("status").GetString());
        Assert.Equal(pdf.Length, status.GetProperty("size").GetInt64());
        Assert.Equal("application/pdf", download.Content.Headers.ContentType!.MediaType);
        Assert.Equal("Hello.pdf", download.Content.Headers.ContentDisposition!.FileNameStar);
        Assert.True(download.Headers.CacheControl!.NoStore);
        using var document = PdfDocument.Open(pdf);
        Assert.Contains("Helloqueue", string.Concat(document.GetPage(1).Letters.Select(l => l.Value)).Replace(" ", ""));

        var file = Assert.Single(Directory.GetFiles(app.Results));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));

        Assert.Equal(HttpStatusCode.NoContent, (await app.Send(HttpMethod.Delete, $"jobs/{id}")).StatusCode);
        Assert.Empty(Directory.GetFiles(app.Results));
        Assert.Equal(HttpStatusCode.NotFound, (await app.Send(HttpMethod.Get, $"jobs/{id}")).StatusCode);
    }

    [Fact]
    public async Task The_status_link_is_right_with_a_trailing_slash_and_many_watchers_all_finish()
    {
        await using var app = await QueueApp.StartAsync();
        var accepted = await app.Send(HttpMethod.Post, "enqueue/", content: JsonContent.Create(new { report = "Hello.cshtml" }));
        var id = (await accepted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetString()!;

        Assert.Equal($"/api/reports/jobs/{id}", accepted.Headers.Location!.OriginalString);
        var watchers = Enumerable.Range(0, 50).Select(_ => Task.Run(() => app.Finished(id))).ToList();
        await Task.Delay(100);
        app.Converter.Release();
        Assert.All(await Task.WhenAll(watchers), job => Assert.Equal(ReportJobState.Completed, job.State));
    }

    [Fact]
    public async Task Only_the_owner_can_see_a_job()
    {
        await using var app = await QueueApp.StartAsync();
        app.Converter.Release();
        var id = await app.EnqueueId("alice");
        await app.Finished(id);

        foreach (var (method, path) in new[] { (HttpMethod.Get, ""), (HttpMethod.Get, "/events"), (HttpMethod.Get, "/download"), (HttpMethod.Delete, "") })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await app.Send(method, $"jobs/{id}{path}", "bob")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await app.Send(method, $"jobs/{id}{path}", null)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await app.Send(HttpMethod.Get, $"jobs/{id}/download", "alice")).StatusCode);

        // Jobs queued by the application itself, without an owner, are nobody's over HTTP.
        app.Converter.Release();
        var internalJob = await app.Queue.EnqueueAsync(new ReportJobSubmission("Hello.cshtml"));
        Assert.Equal(HttpStatusCode.NotFound, (await app.Send(HttpMethod.Get, $"jobs/{internalJob.Id}")).StatusCode);
    }

    [Fact]
    public async Task Enqueue_accepts_only_what_the_application_allows()
    {
        await using var app = await QueueApp.StartAsync(o => o.MaxRequestModelLength = 100);

        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Enqueue(user: null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Enqueue(user: "nameless")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Enqueue("Secret.cshtml")).StatusCode);
        // Refused the same way whether or not the report exists, so the answer does not reveal which ones do.
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Enqueue("Missing.cshtml")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Enqueue("_Layouts/_L.cshtml")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Enqueue("../Hello.cshtml")).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await app.Enqueue(model: new { Name = new string('x', 200) })).StatusCode);
        // What a form on another site could send.
        var form = await app.Send(HttpMethod.Post, "enqueue",
            content: new StringContent("""{"report":"Hello.cshtml"}""", System.Text.Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, form.StatusCode);
        Assert.Empty(app.Converter.Requests);
    }

    [Fact]
    public async Task The_server_chooses_the_settings_not_the_caller()
    {
        await using var app = await QueueApp.StartAsync();
        app.Converter.Release();

        var response = await app.Send(HttpMethod.Post, "enqueue", content: JsonContent.Create(new
        {
            report = "Hello.cshtml",
            options = new { tenant = "other", enableJavaScript = true },
            owner = "bob",
        }));
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetString()!;
        var job = await app.Finished(id);

        var request = Assert.Single(app.Converter.Requests);
        Assert.Null(request.Options.Tenant);
        Assert.False(request.Options.EnableJavaScript);
        Assert.Contains("for alice", request.Html);
        Assert.Equal(TimeSpan.FromMinutes(5), request.Options.Timeout);
        Assert.EndsWith("alice", job.Owner);
    }

    [Fact]
    public async Task Failures_are_reported_without_internal_details()
    {
        await using var app = await QueueApp.StartAsync();
        app.Converter.Release();

        var id = await app.EnqueueId(model: new { Name = "explode" });
        var job = await app.Finished(id);
        var body = await (await app.Send(HttpMethod.Get, $"jobs/{id}")).Content.ReadAsStringAsync();

        Assert.Equal(ReportJobState.Failed, job.State);
        Assert.Contains("secret-internal-detail", job.Error);
        Assert.Contains("\"status\":\"failed\"", body);
        Assert.DoesNotContain("secret", body);
        Assert.Equal(HttpStatusCode.Conflict, (await app.Send(HttpMethod.Get, $"jobs/{id}/download")).StatusCode);
        Assert.Empty(Directory.GetFiles(app.Results));
    }

    [Fact]
    public async Task The_queue_and_each_owner_are_limited()
    {
        await using var app = await QueueApp.StartAsync(o =>
        {
            o.Workers = 1;
            o.Capacity = 2;
            o.MaxPendingJobsPerOwner = 2;
        });

        var first = await app.EnqueueId("alice");
        await QueueApp.Until(() => app.Converter.Requests.Count == 1); // the worker is now busy with it
        var second = await app.EnqueueId("alice");
        var ownLimit = await app.Enqueue(user: "alice");
        var third = await app.EnqueueId("bob");
        var queueFull = await app.Enqueue(user: "carol");

        Assert.Equal(HttpStatusCode.TooManyRequests, ownLimit.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, queueFull.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(30), queueFull.Headers.RetryAfter!.Delta);
        Assert.Equal(ReportJobState.Queued, (await app.Queue.FindAsync(second))!.State);
        Assert.Equal(HttpStatusCode.Conflict, (await app.Send(HttpMethod.Get, $"jobs/{first}/download")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await app.Send(HttpMethod.Delete, $"jobs/{first}")).StatusCode);

        app.Converter.Release(3);
        foreach (var id in new[] { first, second, third })
            Assert.Equal(ReportJobState.Completed, (await app.Finished(id)).State);
    }

    [Fact]
    public async Task Stored_jobs_per_owner_are_limited()
    {
        await using var app = await QueueApp.StartAsync(o => o.MaxStoredJobsPerOwner = 1);
        app.Converter.Release(2);
        var id = await app.EnqueueId();
        await app.Finished(id);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await app.Enqueue()).StatusCode);
        await app.Send(HttpMethod.Delete, $"jobs/{id}");
        Assert.Equal(HttpStatusCode.Accepted, (await app.Enqueue()).StatusCode);
    }

    [Fact]
    public async Task Finished_jobs_and_leftover_files_expire_but_other_files_stay()
    {
        var folder = Directory.CreateTempSubdirectory("reportforge-queue-old-");
        var results = Directory.CreateDirectory(Path.Combine(folder.FullName, "App_Data", "report-jobs"));
        string[] leftovers = [new string('a', 32) + ".pdf", new string('b', 32) + ".pdf.partial"];
        foreach (var name in leftovers.Append("keep.pdf"))
        {
            File.WriteAllText(Path.Combine(results.FullName, name), "x");
            File.SetLastWriteTimeUtc(Path.Combine(results.FullName, name), DateTime.UtcNow.AddDays(-1));
        }

        await using (var app = await QueueApp.StartAsync(o => o.Retention = TimeSpan.FromSeconds(1), folder: folder))
        {
            app.Converter.Release();
            var id = await app.EnqueueId();
            await app.Finished(id);

            await QueueApp.Until(() => app.Queue.FindAsync(id).Result is null);
            await QueueApp.Until(() => results.GetFiles().Length == 1);
            Assert.Equal("keep.pdf", results.GetFiles()[0].Name);
            Assert.Equal(HttpStatusCode.NotFound, (await app.Send(HttpMethod.Get, $"jobs/{id}/download")).StatusCode);
        }
        folder.Delete(recursive: true);
    }

    [Fact]
    public async Task Stopping_fails_unfinished_jobs_and_leaves_no_partial_files()
    {
        var store = new KeptStore();
        await using var app = await QueueApp.StartAsync(o => o.Workers = 1, store: store);
        var running = await app.EnqueueId();
        await QueueApp.Until(() => app.Converter.Requests.Count == 1);
        var waiting = await app.EnqueueId();

        await app.StopAsync();

        foreach (var id in new[] { running, waiting })
        {
            var job = (await store.FindAsync(id))!;
            Assert.Equal(ReportJobState.Failed, job.State);
            Assert.Contains("stopped", job.Error);
        }
        Assert.Empty(Directory.GetFiles(app.Results));
    }

    [Fact]
    public async Task After_a_restart_old_unfinished_jobs_are_failed_and_new_ones_run()
    {
        var store = new KeptStore();
        // What a process that was killed would leave behind.
        await store.SaveAsync(new ReportJob(new string('c', 32), "Hello.cshtml", null, ReportJobState.Running,
            DateTimeOffset.UtcNow.AddMinutes(-5)));

        await using var app = await QueueApp.StartAsync(store: store);
        app.Converter.Release();
        var fresh = await app.EnqueueId();

        Assert.Equal(ReportJobState.Failed, (await store.FindAsync(new string('c', 32)))!.State);
        Assert.Equal(ReportJobState.Completed, (await app.Finished(fresh)).State);
    }

    [Fact]
    public async Task Typed_models_can_be_queued_by_the_application()
    {
        await using var app = await QueueApp.StartAsync();
        app.Converter.Release();

        var job = await app.Queue.EnqueueAsync(new ReportJobSubmission("Hello.cshtml") { Model = new { Name = "typed" } });
        await app.Finished(job.Id);

        Assert.Contains("Hello typed", Assert.Single(app.Converter.Requests).Html);
        await using var pdf = await app.Queue.OpenResultAsync(job.Id);
        Assert.Equal("%PDF-fake", await new StreamReader(pdf!).ReadToEndAsync());
        await Assert.ThrowsAsync<ArgumentException>(() => app.Queue.EnqueueAsync(
            new ReportJobSubmission("Hello.cshtml") { Model = 1, Json = "{}" }));
    }

    [Fact]
    public async Task A_longer_time_limit_applies_to_one_document()
    {
        await using var host = await QueueApp.StartAsync(realPdf: true,
            configure: o => o.PdfTimeout = TimeSpan.FromMilliseconds(1));

        var job = await host.Queue.EnqueueAsync(new ReportJobSubmission("Hello.cshtml") { Model = new { Name = "x" } });
        var failed = await host.Finished(job.Id);
        var longer = await host.Queue.EnqueueAsync(new ReportJobSubmission("Hello.cshtml")
        {
            Model = new { Name = "x" },
            Options = new PdfRenderOptions { Timeout = TimeSpan.FromMinutes(1) },
        });

        Assert.Equal(ReportJobState.Failed, failed.State);
        Assert.Contains("did not finish within", failed.Error);
        Assert.Equal(ReportJobState.Completed, (await host.Finished(longer.Id)).State);
    }
}
