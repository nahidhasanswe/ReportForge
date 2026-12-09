using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AspNet.Core.ReportForge.EntityFrameworkCore.Tests;

/// <summary>Holds conversions until released, so that a job can be caught while it is printing.</summary>
internal sealed class HeldConverter : IPdfConverter
{
    private readonly SemaphoreSlim _gate = new(0);
    public ConcurrentQueue<string> Printed { get; } = new();

    public void Release(int count = 100) => _gate.Release(count);

    public async Task<byte[]> ConvertAsync(PdfConversionRequest request, CancellationToken cancellationToken = default)
    {
        Printed.Enqueue(request.Html);
        await _gate.WaitAsync(cancellationToken);
        return "%PDF-fake"u8.ToArray();
    }
}

/// <summary>An application whose background queue lives in the database. Several can share one database and folder.</summary>
internal sealed class DurableApp : IAsyncDisposable
{
    private WebApplication _app = null!;

    public DirectoryInfo Folder { get; private init; } = null!;
    public HeldConverter Converter { get; } = new();
    public IReportQueue Queue => _app.Services.GetRequiredService<IReportQueue>();
    public IReportJobStore Store => _app.Services.GetRequiredService<IReportJobStore>();

    public static DirectoryInfo NewFolder()
    {
        var folder = Directory.CreateTempSubdirectory("reportforge-durable-");
        Directory.CreateDirectory(Path.Combine(folder.FullName, "Reports"));
        File.WriteAllText(Path.Combine(folder.FullName, "Reports", "Hello.cshtml"), "<h1>Hello @Model?.Name</h1>");
        return folder;
    }

    public static async Task<DurableApp> StartAsync(
        string connectionString, DirectoryInfo folder, Action<ReportQueueOptions>? configure = null,
        TimeSpan? shutdown = null, bool durableStore = true)
    {
        var host = new DurableApp { Folder = folder };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(DurableApp).Assembly.GetName().Name,
            ContentRootPath = folder.FullName,
        });
        builder.Logging.ClearProviders();
        if (Environment.GetEnvironmentVariable("REPORTFORGE_TEST_LOG") is { Length: > 0 } logFile)
            builder.Logging.AddProvider(new FileLog(logFile)).SetMinimumLevel(LogLevel.Information); // TEMP
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = shutdown ?? TimeSpan.FromSeconds(1));
        builder.Services.AddDbContext<JobDb>(o => o.UseSqlServer(connectionString));
        if (durableStore) builder.Services.AddReportForgeEfCoreJobStore<JobDb>(durable: true);
        builder.Services.AddSingleton<IPdfConverter>(host.Converter);
        builder.Services.AddReportForge().AddBackgroundReportQueue(o =>
        {
            o.Durable = true;
            o.Workers = 2;
            o.PollInterval = TimeSpan.FromMilliseconds(100);
            o.LeaseDuration = TimeSpan.FromSeconds(2);
            configure?.Invoke(o);
        });
        host._app = builder.Build();
        await host._app.StartAsync();
        return host;
    }

    public Task StopAsync() => _app.StopAsync();

    public async Task<ReportJob> Finished(string id)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        ReportJob? last = null;
        await foreach (var job in Queue.WatchAsync(id, timeout.Token)) last = job;
        return Assert.IsType<ReportJob>(last);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}

public sealed class DurableQueueTests(SqlDatabase database) : IClassFixture<SqlDatabase>, IAsyncLifetime
{
    private ServiceProvider _setup = null!;

    public async Task InitializeAsync()
    {
        if (SqlServerFactAttribute.Server is null) return;
        _setup = await JobDbSetup.StartAsync(database.ConnectionString);
    }

    public async Task DisposeAsync()
    {
        if (_setup is not null) await _setup.DisposeAsync();
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition());
    }

    [SqlServerFact]
    public async Task A_queued_job_is_printed_and_recorded()
    {
        var folder = DurableApp.NewFolder();
        await using var app = await DurableApp.StartAsync(database.ConnectionString, folder);
        app.Converter.Release();

        var job = await app.Queue.EnqueueAsync(new ReportJobSubmission("Hello.cshtml") { Json = """{"Name":"json"}""" });
        var done = await app.Finished(job.Id);

        Assert.Equal(ReportJobState.Completed, done.State);
        await using var pdf = (await app.Queue.OpenResultAsync(job.Id))!;
        Assert.Equal("%PDF-fake", await new StreamReader(pdf).ReadToEndAsync());
        Assert.Contains("Hello json", app.Converter.Printed.Single());
    }

    [SqlServerFact]
    public async Task A_model_passed_as_an_object_is_stored_as_json_and_printed_from_it()
    {
        await using var app = await DurableApp.StartAsync(database.ConnectionString, DurableApp.NewFolder());
        app.Converter.Release();

        var job = await app.Queue.EnqueueAsync(new ReportJobSubmission("Hello.cshtml")
        {
            Model = new { Name = "object" },
            Options = new PdfRenderOptions { Landscape = true, Margins = PdfMargins.All("1cm"), Watermark = "DRAFT" },
        });

        Assert.Equal(ReportJobState.Completed, (await app.Finished(job.Id)).State);
        Assert.Contains("Hello object", app.Converter.Printed.Single());
    }

    private sealed class Loop
    {
        public Loop? Self { get; set; }
    }

    [SqlServerFact]
    public async Task A_model_that_cannot_be_stored_is_refused_when_it_is_queued()
    {
        await using var app = await DurableApp.StartAsync(database.ConnectionString, DurableApp.NewFolder());
        var loop = new Loop();
        loop.Self = loop;

        await Assert.ThrowsAsync<ArgumentException>(() =>
            app.Queue.EnqueueAsync(new ReportJobSubmission("Hello.cshtml") { Model = loop }));

        Assert.Empty(await app.Store.ListAsync());
    }

    [SqlServerFact]
    public async Task Jobs_wait_through_a_restart_and_are_printed_by_the_next_run_without_failing()
    {
        var folder = DurableApp.NewFolder();
        var ids = new List<string>();
        await using (var first = await DurableApp.StartAsync(database.ConnectionString, folder))
        {
            // Two print (and are held), one waits. The application is then stopped.
            for (var i = 0; i < 3; i++)
                ids.Add((await first.Queue.EnqueueAsync(new ReportJobSubmission("Hello.cshtml") { Json = $$"""{"Name":"n{{i}}"}""" })).Id);
            await Until(() => first.Converter.Printed.Count == 2);

            await first.StopAsync();
        }

        foreach (var id in ids) // Back in the queue, not failed.
        {
            var job = await new DirectStore(database.ConnectionString).FindAsync(id);
            Assert.Equal(ReportJobState.Queued, job!.State);
        }

        await using var second = await DurableApp.StartAsync(database.ConnectionString, folder);
        second.Converter.Release();
        foreach (var id in ids)
        {
            var done = await second.Finished(id);
            Assert.Equal(ReportJobState.Completed, done.State);
            await using var pdf = (await second.Queue.OpenResultAsync(id))!;
            Assert.Equal("%PDF-fake", await new StreamReader(pdf).ReadToEndAsync());
        }
        Assert.Equal(3, second.Converter.Printed.Count);
    }

    [SqlServerFact]
    public async Task A_job_whose_application_crashed_is_taken_over_when_the_lease_runs_out()
    {
        var store = new DirectStore(database.ConnectionString);
        var job = new ReportJob(Guid.NewGuid().ToString("N"), "Hello.cshtml", "alice", ReportJobState.Queued, DateTimeOffset.UtcNow);
        await store.EnqueueAsync(job, new ReportJobPayload("""{"Name":"crashed"}""", null));
        // Another process took it, started printing and died: nobody renews its lease.
        Assert.NotNull(await store.ClaimNextAsync("dead-process.0", TimeSpan.FromMilliseconds(500)));

        await using var app = await DurableApp.StartAsync(database.ConnectionString, DurableApp.NewFolder());
        app.Converter.Release();

        var done = await app.Finished(job.Id);
        Assert.Equal(ReportJobState.Completed, done.State);
        Assert.Contains("Hello crashed", app.Converter.Printed.Single());
    }

    [SqlServerFact]
    public async Task A_report_that_fails_to_print_is_failed_not_retried()
    {
        await using var app = await DurableApp.StartAsync(database.ConnectionString, DurableApp.NewFolder());
        app.Converter.Release();

        var job = await app.Queue.EnqueueAsync(new ReportJobSubmission("Missing.cshtml") { Json = "{}" });
        var done = await app.Finished(job.Id);

        Assert.Equal(ReportJobState.Failed, done.State);
        Assert.NotNull(done.Error);
        Assert.Empty(app.Converter.Printed);
    }

    [SqlServerFact]
    public async Task Durable_jobs_with_a_store_that_is_not_durable_stop_the_application_from_starting()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => DurableApp.StartAsync(
            database.ConnectionString, DurableApp.NewFolder(), durableStore: false));

        Assert.Contains("IDurableReportJobStore", ex.Message);
    }

    /// <summary>The store on its own, as another process would see the database.</summary>
    private sealed class DirectStore : IDurableReportJobStore
    {
        private readonly ServiceProvider _services;
        private readonly IDurableReportJobStore _inner;

        public DirectStore(string connectionString)
        {
            var services = new ServiceCollection();
            services.AddDbContext<JobDb>(o => o.UseSqlServer(connectionString));
            services.AddReportForgeEfCoreJobStore<JobDb>();
            _services = services.BuildServiceProvider();
            _inner = (IDurableReportJobStore)_services.GetRequiredService<IReportJobStore>();
        }

        public Task SaveAsync(ReportJob job, CancellationToken c = default) => _inner.SaveAsync(job, c);
        public Task<ReportJob?> FindAsync(string id, CancellationToken c = default) => _inner.FindAsync(id, c);
        public Task<IReadOnlyList<ReportJob>> ListAsync(CancellationToken c = default) => _inner.ListAsync(c);
        public Task RemoveAsync(string id, CancellationToken c = default) => _inner.RemoveAsync(id, c);
        public Task EnqueueAsync(ReportJob job, ReportJobPayload p, CancellationToken c = default) => _inner.EnqueueAsync(job, p, c);
        public Task<int> CountQueuedAsync(CancellationToken c = default) => _inner.CountQueuedAsync(c);
        public Task<ClaimedReportJob?> ClaimNextAsync(string w, TimeSpan l, CancellationToken c = default) => _inner.ClaimNextAsync(w, l, c);
        public Task<bool> RenewLeaseAsync(string id, string w, TimeSpan l, CancellationToken c = default) => _inner.RenewLeaseAsync(id, w, l, c);
        public Task<bool> CompleteAsync(string id, string w, long s, CancellationToken c = default) => _inner.CompleteAsync(id, w, s, c);
        public Task<bool> FailAsync(string id, string w, string e, CancellationToken c = default) => _inner.FailAsync(id, w, e, c);
        public Task<bool> ReleaseAsync(string id, string w, CancellationToken c = default) => _inner.ReleaseAsync(id, w, c);
        public Task<IReadOnlyList<string>> ListExpiredAsync(CancellationToken c = default) => _inner.ListExpiredAsync(c);
        public Task<bool> CompleteExpiredAsync(string id, long s, CancellationToken c = default) => _inner.CompleteExpiredAsync(id, s, c);
        public Task<IReadOnlyList<string>> RequeueExpiredAsync(IReadOnlyCollection<string> ids, int m, CancellationToken c = default) => _inner.RequeueExpiredAsync(ids, m, c);
    }
}

// TEMP
internal sealed class FileLog(string path) : ILoggerProvider
{
    public ILogger CreateLogger(string category) => new L(path);
    public void Dispose() { }
    private sealed class L(string path) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {logLevel} {formatter(state, exception)} {exception}\n");
    }
}
