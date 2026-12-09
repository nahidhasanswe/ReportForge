using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AspNet.Core.ReportForge;

// Takes durable report jobs from the database and never finishes printing them.
// REPORTFORGE_CRASH_SQL: connection string. REPORTFORGE_CRASH_FOLDER: content root, with a Reports folder.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    ContentRootPath = Environment.GetEnvironmentVariable("REPORTFORGE_CRASH_FOLDER")!,
});
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddDbContext<CrashDb>(o => o.UseSqlServer(Environment.GetEnvironmentVariable("REPORTFORGE_CRASH_SQL")));
builder.Services.AddReportForgeEfCoreJobStore<CrashDb>(durable: true);
builder.Services.AddSingleton<IPdfConverter, NeverFinishes>();
builder.Services.AddReportForge().AddBackgroundReportQueue(o =>
{
    o.Workers = 1;
    o.PollInterval = TimeSpan.FromMilliseconds(100);
    o.LeaseDuration = TimeSpan.FromSeconds(2);
});

var app = builder.Build();
await app.StartAsync();
Console.WriteLine("ready");
await app.WaitForShutdownAsync();

internal sealed class CrashDb(DbContextOptions<CrashDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyReportForgeJobs();
}

internal sealed class NeverFinishes : IPdfConverter
{
    public async Task<byte[]> ConvertAsync(PdfConversionRequest request, CancellationToken cancellationToken = default)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return [];
    }
}
