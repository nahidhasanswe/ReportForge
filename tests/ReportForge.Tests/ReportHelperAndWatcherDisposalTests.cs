using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace AspNet.Core.ReportForge.Tests;

public sealed class ReportHelperAndWatcherDisposalTests
{
    private sealed class FakeAssets(string path) : IReportAssetProvider
    {
        public string? LastTenant { get; private set; }

        public ReportAsset? Find(string relativePath, string? tenant = null)
        {
            LastTenant = tenant;
            return relativePath == "logo.png" ? new ReportAsset(path, "image/png") : null;
        }
    }

    [Fact]
    public void The_helper_can_be_created_in_a_unit_test_of_a_consumer()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(file, [1, 2, 3]);
            var assets = new FakeAssets(file);

            var helper = ReportRazorHelper.Create(assets, "acme");

            Assert.Equal("acme", helper.Tenant);
            Assert.Equal("data:image/png;base64,AQID", helper.ImageBase64("/logo.png"));
            Assert.Equal("acme", assets.LastTenant);
            Assert.Contains("<svg", helper.QrCode("x").ToString());
            Assert.Throws<InvalidOperationException>(() => helper.ImageBase64("missing.png"));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task A_disposed_watcher_lets_go_of_its_signal_and_ignores_late_events()
    {
        var fixture = new ReportFixture();
        await fixture.InitializeAsync();
        var catalog = fixture.Services.GetRequiredService<IReportCatalog>();
        using var cancel = new CancellationTokenSource();
        var changes = catalog.WatchAsync(cancel.Token).GetAsyncEnumerator(cancel.Token);
        var next = changes.MoveNextAsync().AsTask(); // starts the watcher
        var watcher = fixture.Services.GetRequiredService<Discovery.ReportFileWatcher>();

        watcher.Dispose();
        watcher.Dispose();
        await fixture.DisposeAsync();

        var signal = (SemaphoreSlim)typeof(Discovery.ReportFileWatcher)
            .GetField("_signal", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(watcher)!;
        Assert.Throws<ObjectDisposedException>(() => signal.Release());
        cancel.Cancel();
        try { await next; } catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
    }
}
