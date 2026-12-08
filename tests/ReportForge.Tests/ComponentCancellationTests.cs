using AspNet.Core.ReportForge.Tests.Components;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AspNet.Core.ReportForge.Tests;

/// <summary>A scoped service, as a database context would be.</summary>
public sealed class Probe : IDisposable
{
    public static Probe? Last;
    public Probe() => Last = this;
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool Disposed { get; private set; }
    public bool UsedAfterDispose { get; set; }
    public void Dispose() => Disposed = true;
}

public sealed class ComponentCancellationTests
{
    [Fact]
    public async Task A_cancelled_render_keeps_its_services_until_the_component_has_finished()
    {
        var temp = Directory.CreateTempSubdirectory("reportforge-cancel-");
        Directory.CreateDirectory(Path.Combine(temp.FullName, "Reports"));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = temp.FullName });
        builder.Logging.ClearProviders();
        builder.Services.AddScoped<Probe>();
        builder.Services.AddReportForge().AddRazorReport<Lingering>("Lingering.razor");
        await using var app = builder.Build();
        using var cancel = new CancellationTokenSource();

        var render = app.Services.GetRequiredService<IReportEngine>()
            .RenderHtmlAsync("Lingering.razor", null, cancellationToken: cancel.Token);
        while (Probe.Last is null) await Task.Delay(10);
        var probe = Probe.Last;
        await probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancel.Cancel();

        // The caller is released at once...
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => render.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(probe.Disposed);
        // ...and the services go away only when the component is done with them.
        probe.Release.SetResult();
        await probe.Finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(probe.UsedAfterDispose);
        for (var i = 0; i < 200 && !probe.Disposed; i++) await Task.Delay(10);
        Assert.True(probe.Disposed);
        temp.Delete(recursive: true);
    }
}
