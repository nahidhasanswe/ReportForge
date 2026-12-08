using Microsoft.Extensions.DependencyInjection;

namespace AspNet.Core.ReportForge.Tests;

/// <summary>Runs every scenario with operating system events and with polling.</summary>
public abstract class WatcherTests(bool polling) : IAsyncLifetime
{
    private readonly ReportFixture _fixture = new()
    {
        Configure = o => { o.UsePollingWatcher = polling; o.PollingInterval = TimeSpan.FromMilliseconds(200); }
    };
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(30));
    private IAsyncEnumerator<ReportChangeSet> _changes = null!;
    private Task<bool> _next = null!;

    private IReportEngine Engine => _fixture.Engine;
    private string FullPath(string relative) => Path.Combine(_fixture.Root, relative);

    public async Task InitializeAsync()
    {
        await _fixture.InitializeAsync();
        _changes = _fixture.Services.GetRequiredService<IReportCatalog>()
            .WatchAsync(_timeout.Token).GetAsyncEnumerator();
        _next = _changes.MoveNextAsync().AsTask();
        // Let events for the fixture's own files settle, then ignore them.
        while (await Task.WhenAny(_next, Task.Delay(1500)) == _next) await NextChangeAsync();
    }

    public async Task DisposeAsync()
    {
        await _timeout.CancelAsync();
        try { await _next; } catch (OperationCanceledException) { }
        await _changes.DisposeAsync();
        await _fixture.DisposeAsync();
        _timeout.Dispose();
    }

    private async Task<ReportChangeSet> NextChangeAsync()
    {
        Assert.True(await _next.WaitAsync(TimeSpan.FromSeconds(10)));
        var change = _changes.Current;
        _next = _changes.MoveNextAsync().AsTask();
        return change;
    }

    [Fact]
    public async Task Reports_added_modified_and_deleted_files()
    {
        _fixture.Write("Sub/New.cshtml", "one");
        Assert.Equal(["Sub/New.cshtml"], (await NextChangeAsync()).Added);

        _fixture.Write("Sub/New.cshtml", "one and more");
        Assert.Equal(["Sub/New.cshtml"], (await NextChangeAsync()).Modified);

        File.Delete(FullPath("Sub/New.cshtml"));
        Assert.Equal(["Sub/New.cshtml"], (await NextChangeAsync()).Deleted);
    }

    [Fact]
    public async Task Reports_a_folder_rename_as_its_files_moving()
    {
        Directory.Move(FullPath("Invoice"), FullPath("Bill"));

        // A scan running during the move can see the old files gone before it sees the new ones.
        var added = new SortedSet<string>(StringComparer.Ordinal);
        var deleted = new SortedSet<string>(StringComparer.Ordinal);
        while (added.Count < 2 || deleted.Count < 2)
        {
            var change = await NextChangeAsync();
            added.UnionWith(change.Added);
            deleted.UnionWith(change.Deleted);
        }

        Assert.Equal(["Bill/Invoice.cshtml", "Bill/_Local.cshtml"], added);
        Assert.Equal(["Invoice/Invoice.cshtml", "Invoice/_Local.cshtml"], deleted);
    }

    [Fact]
    public async Task A_burst_of_writes_to_several_files_arrives_together()
    {
        for (var i = 0; i < 5; i++) _fixture.Write($"Burst{i}.css", "a{}");

        var added = new List<string>((await NextChangeAsync()).Added);
        // Polling may split a burst across two checks; events are debounced into one.
        if (polling && added.Count < 5) added.AddRange((await NextChangeAsync()).Added);

        Assert.Equal(5, added.Distinct().Count());
    }

    [Fact]
    public async Task Once_notified_a_render_already_uses_a_save_by_rename()
    {
        Assert.Contains("shared-stamp", await Engine.RenderHtmlAsync("ByName.cshtml"));

        // Many editors write a temporary file and rename it over the original.
        var temp = FullPath("_Partials/_Stamp.cshtml.tmp");
        File.WriteAllText(temp, "<i>new-stamp</i>");
        File.Move(temp, FullPath("_Partials/_Stamp.cshtml"), overwrite: true);
        var change = await NextChangeAsync();

        Assert.Equal(["_Partials/_Stamp.cshtml"], change.Modified);
        Assert.Empty(change.Added);
        // No waiting or retrying: the notification promises the new content.
        Assert.Contains("new-stamp", await Engine.RenderHtmlAsync("ByName.cshtml"));
    }

    [Fact]
    public async Task A_report_that_was_missing_renders_once_notified()
    {
        await Assert.ThrowsAsync<ReportNotFoundException>(() => Engine.RenderHtmlAsync("Later.cshtml"));

        _fixture.Write("Later.cshtml", "arrived");
        await NextChangeAsync();

        Assert.Contains("arrived", await Engine.RenderHtmlAsync("Later.cshtml"));
    }

    [Fact]
    public async Task Shutting_down_ends_the_subscription()
    {
        _fixture.Services.GetRequiredService<AspNet.Core.ReportForge.Discovery.ReportFileWatcher>().Dispose();

        Assert.False(await _next.WaitAsync(TimeSpan.FromSeconds(5)));
        _next = Task.FromResult(false);
    }
}

public sealed class EventWatcherTests() : WatcherTests(polling: false);

public sealed class PollingWatcherTests() : WatcherTests(polling: true);
