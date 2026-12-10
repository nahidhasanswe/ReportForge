using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AspNet.Core.ReportForge.EntityFrameworkCore.Tests;

public sealed class DurableCrashTests(SqlDatabase database) : IClassFixture<SqlDatabase>, IAsyncLifetime
{
    private ServiceProvider _setup = null!;
    private IDurableReportJobStore Store => (IDurableReportJobStore)_setup.GetRequiredService<IReportJobStore>();

    public async Task InitializeAsync()
    {
        if (SqlServerFactAttribute.Server is null) return;
        _setup = await JobDbSetup.StartAsync(database.ConnectionString);
    }

    public async Task DisposeAsync()
    {
        if (_setup is not null) await _setup.DisposeAsync();
    }

    private static string CrashHost()
    {
        // tests/ReportForge.EntityFrameworkCore.Tests/bin/<Configuration>/net10.0/ -> the same of the other project.
        var framework = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        var configuration = framework.Parent!;
        var tests = configuration.Parent!.Parent!.Parent!;
        return Path.Combine(tests.FullName, "ReportForge.DurableCrashHost", "bin", configuration.Name, framework.Name,
            "ReportForge.DurableCrashHost.dll");
    }

    [SqlServerFact]
    public async Task A_job_in_an_application_killed_while_printing_is_printed_by_the_next_one()
    {
        var folder = DurableApp.NewFolder();
        var job = new ReportJob(Guid.NewGuid().ToString("N"), "Hello.cshtml", "alice", ReportJobState.Queued, DateTimeOffset.UtcNow);
        await Store.EnqueueAsync(job, new ReportJobPayload("""{"Name":"survivor"}""", null));

        var start = new ProcessStartInfo("dotnet", $"\"{CrashHost()}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["REPORTFORGE_CRASH_SQL"] = database.ConnectionString;
        start.Environment["REPORTFORGE_CRASH_FOLDER"] = folder.FullName;
        using var child = Process.Start(start)!;
        try
        {
            // It takes the job and starts printing, which never ends.
            for (var i = 0; i < 600 && (await Store.FindAsync(job.Id))!.State != ReportJobState.Running; i++)
            {
                // Only read its output once it has ended: while it runs, reading would wait for ever.
                if (child.HasExited)
                    Assert.Fail($"The test application ended: {await child.StandardError.ReadToEndAsync()}{await child.StandardOutput.ReadToEndAsync()}");
                await Task.Delay(50);
            }
            Assert.Equal(ReportJobState.Running, (await Store.FindAsync(job.Id))!.State);
        }
        finally
        {
            child.Kill(entireProcessTree: true); // No shutdown, no release: as if the machine lost power.
            await child.WaitForExitAsync();
        }
        Assert.Equal(ReportJobState.Running, (await Store.FindAsync(job.Id))!.State); // Nobody has said otherwise.

        await using var next = await DurableApp.StartAsync(database.ConnectionString, folder);
        next.Converter.Release();

        var done = await next.Finished(job.Id);
        // Says why, when it fails: a state alone does not tell a slow machine from a bug.
        Assert.True(done.State == ReportJobState.Completed, $"The job ended as {done.State} with error: {done.Error}");
        Assert.Contains("Hello survivor", next.Converter.Printed.Single());
    }

    [SqlServerFact]
    public async Task A_job_printed_just_before_its_application_died_is_completed_not_printed_again()
    {
        var folder = DurableApp.NewFolder();
        var job = new ReportJob(Guid.NewGuid().ToString("N"), "Hello.cshtml", "alice", ReportJobState.Queued, DateTimeOffset.UtcNow);
        await Store.EnqueueAsync(job, new ReportJobPayload("""{"Name":"done"}""", null));
        Assert.NotNull(await Store.ClaimNextAsync("dead-process.0", TimeSpan.FromMilliseconds(300)));
        // The PDF reached the folder, the record was never updated.
        var results = Directory.CreateDirectory(Path.Combine(folder.FullName, "App_Data", "report-jobs"));
        await File.WriteAllBytesAsync(Path.Combine(results.FullName, job.Id + ".pdf"), "%PDF-already"u8.ToArray());

        await using var next = await DurableApp.StartAsync(database.ConnectionString, folder);
        next.Converter.Release();

        var done = await next.Finished(job.Id);
        Assert.Equal(ReportJobState.Completed, done.State);
        Assert.Equal("%PDF-already".Length, done.Size);
        Assert.Empty(next.Converter.Printed);
        await using var pdf = (await next.Queue.OpenResultAsync(job.Id))!;
        Assert.Equal("%PDF-already", await new StreamReader(pdf).ReadToEndAsync());
    }
}
