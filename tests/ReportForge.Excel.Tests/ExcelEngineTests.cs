using Microsoft.Extensions.DependencyInjection;

namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class ExcelEngineTests
{
    private sealed class FakeMemory : IMemoryLoad { public double Fraction { get; set; } }

    [Fact]
    public async Task A_list_over_MaxRows_is_refused_before_a_workbook_is_built_and_is_not_enumerated_past_the_limit()
    {
        await using var host = new ExcelHost(o => o.MaxRows = 100);
        host.Write("R.xlsx", Templates.Table());
        var enumerated = 0;
        IEnumerable<Line> Lines() { for (var i = 0; i < 1_000_000; i++) { enumerated++; yield return new Line("x", 1, 1m); } }
        var model = new Dictionary<string, object?> { ["Customer"] = "c", ["Date"] = DateTime.Now, ["Items"] = Lines() };

        var error = await Assert.ThrowsAsync<ReportLimitExceededException>(() => host.Engine.RenderExcelAsync("R.xlsx", model));

        Assert.Equal("MaxRows", error.Limit);
        Assert.True(enumerated <= 101);
    }

    [Fact]
    public async Task MaxCells_counts_columns_too()
    {
        await using var host = new ExcelHost(o => { o.MaxRows = 400; o.MaxCells = 500; });
        host.Write("R.xlsx", Templates.Wide(10));
        var model = new Dictionary<string, object?> { ["Items"] = Enumerable.Range(0, 100).Select(i => new Line("x", 1, 1m)).ToList() };

        var error = await Assert.ThrowsAsync<ReportLimitExceededException>(() => host.Engine.RenderExcelAsync("R.xlsx", model));

        Assert.Equal("MaxCells", error.Limit);
    }

    [Fact]
    public async Task A_workbook_over_MaxOutputBytes_stops_with_a_limit_error()
    {
        await using var host = new ExcelHost(o => o.MaxOutputBytes = 5_000);
        host.Write("R.xlsx", Templates.Wide(10));
        var model = new Dictionary<string, object?> { ["Items"] = Enumerable.Range(0, 5_000).Select(i => new Line("name " + i, i, i)).ToList() };

        var error = await Assert.ThrowsAsync<ReportLimitExceededException>(() => host.Engine.RenderExcelAsync("R.xlsx", model));

        Assert.Equal("MaxOutputBytes", error.Limit);
    }

    [Fact]
    public async Task Nothing_reaches_the_destination_when_rendering_fails()
    {
        await using var host = new ExcelHost();
        host.Write("R.xlsx", Templates.Formats());
        using var destination = new MemoryStream();

        await Assert.ThrowsAsync<ReportModelException>(() =>
            host.Engine.RenderExcelToStreamAsync("R.xlsx", destination, new Dictionary<string, object?>()));

        Assert.Equal(0, destination.Length);
    }

    [Fact]
    public async Task The_stream_overload_writes_a_whole_workbook()
    {
        await using var host = new ExcelHost();
        host.Write("R.xlsx", Templates.Table());
        using var destination = new MemoryStream();

        await host.Engine.RenderExcelToStreamAsync("R.xlsx", destination, Templates.SampleOrder());

        using var wb = Templates.Open(destination.ToArray());
        Assert.Equal("Item 4", wb.Worksheet("S").Cell("A8").GetString());
    }

    [Fact]
    public async Task A_cancelled_token_stops_the_render_and_leaves_no_output()
    {
        await using var host = new ExcelHost();
        host.Write("R.xlsx", Templates.Table());
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var destination = new MemoryStream();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            host.Engine.RenderExcelToStreamAsync("R.xlsx", destination, Templates.SampleOrder(), cancellationToken: cts.Token));

        Assert.Equal(0, destination.Length);
    }

    [Fact]
    public async Task Cancelling_during_a_long_render_stops_it_between_rows()
    {
        await using var host = new ExcelHost();
        host.Write("R.xlsx", Templates.Wide(10));
        var model = new Dictionary<string, object?> { ["Items"] = Enumerable.Range(0, 80_000).Select(i => new Line("x", 1, 1m)).ToList() };
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.Engine.RenderExcelAsync("R.xlsx", model, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task A_render_over_its_time_limit_fails_with_a_clear_message()
    {
        await using var host = new ExcelHost();
        host.Write("R.xlsx", Templates.Wide(10));
        var model = new Dictionary<string, object?> { ["Items"] = Enumerable.Range(0, 80_000).Select(i => new Line("x", 1, 1m)).ToList() };

        var error = await Assert.ThrowsAsync<ReportExcelException>(() =>
            host.Engine.RenderExcelAsync("R.xlsx", model, new ExcelRenderOptions { Timeout = TimeSpan.FromMilliseconds(50) }));

        Assert.Contains("longer than", error.Message);
    }

    [Fact]
    public async Task A_render_that_cannot_be_interrupted_keeps_its_slot_until_it_really_ends()
    {
        await using var host = new ExcelHost(o => { o.MaxConcurrentRenders = 1; o.QueueWaitTimeout = TimeSpan.FromMilliseconds(100); });
        host.Write("R.xlsx", Templates.Table());
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        // A model whose list blocks while it is read, as a slow database or a stuck call would.
        IEnumerable<Line> Stuck() { started.Set(); release.Wait(); yield return new Line("a", 1, 1m); }
        var model = new Dictionary<string, object?> { ["Customer"] = "c", ["Date"] = DateTime.Now, ["Items"] = Stuck() };

        var first = Assert.ThrowsAsync<ReportExcelException>(() =>
            host.Engine.RenderExcelAsync("R.xlsx", model, new ExcelRenderOptions { Timeout = TimeSpan.FromMilliseconds(200) }));
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
        await first;                                   // the caller was told, but the work still runs

        await Assert.ThrowsAsync<ReportBusyException>(() => host.Engine.RenderExcelAsync("R.xlsx", Templates.SampleOrder()));

        release.Set();                                 // now it ends, and the slot comes back
        for (var i = 0; i < 50; i++)
        {
            try { await host.Engine.RenderExcelAsync("R.xlsx", Templates.SampleOrder()); return; }
            catch (ReportBusyException) { await Task.Delay(100); }
        }
        Assert.Fail("The slot was never given back.");
    }

    [Fact]
    public async Task Renders_in_parallel_never_exceed_MaxConcurrentRenders()
    {
        await using var host = new ExcelHost(o => { o.MaxConcurrentRenders = 2; o.QueueWaitTimeout = TimeSpan.FromSeconds(30); });
        host.Write("R.xlsx", Templates.Table());
        int running = 0, peak = 0;
        IEnumerable<Line> Counted()
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref peak, now);
            Thread.Sleep(80);
            Interlocked.Decrement(ref running);
            yield return new Line("a", 1, 1m);
        }

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => host.Engine.RenderExcelAsync("R.xlsx",
            new Dictionary<string, object?> { ["Customer"] = "c", ["Date"] = DateTime.Now, ["Items"] = Counted() })));

        Assert.True(peak is >= 1 and <= 2, $"peak was {peak}");
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while (value > (seen = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, seen) != seen) { }
    }

    [Fact]
    public async Task A_server_short_of_memory_refuses_new_renders()
    {
        var memory = new FakeMemory { Fraction = 0.95 };
        await using var host = new ExcelHost(services: s => s.AddSingleton<IMemoryLoad>(memory));
        host.Write("R.xlsx", Templates.Table());

        await Assert.ThrowsAsync<ReportBusyException>(() => host.Engine.RenderExcelAsync("R.xlsx", Templates.SampleOrder()));

        memory.Fraction = 0.2;
        Assert.NotEmpty(await host.Engine.RenderExcelAsync("R.xlsx", Templates.SampleOrder()));
    }

    [Fact]
    public async Task Errors_from_inside_the_library_do_not_leak_values()
    {
        await using var host = new ExcelHost();
        host.Write("R.xlsx", Templates.Table());
        IEnumerable<Line> Broken() { yield return new Line("TOP-SECRET", 1, 1m); throw new InvalidOperationException("TOP-SECRET exploded"); }
        var model = new Dictionary<string, object?> { ["Customer"] = "c", ["Date"] = DateTime.Now, ["Items"] = Broken() };

        var error = await Assert.ThrowsAsync<ReportExcelException>(() => host.Engine.RenderExcelAsync("R.xlsx", model));

        Assert.DoesNotContain("TOP-SECRET", error.Message);
    }

    [Fact]
    public async Task The_JSON_methods_say_they_are_not_supported_yet()
    {
        await using var host = new ExcelHost();

        await Assert.ThrowsAsync<NotSupportedException>(() => host.Engine.RenderExcelFromJsonAsync("R.xlsx", "{}"));
    }

    [Fact]
    public async Task A_thousand_rows_render_quickly()
    {
        await using var host = new ExcelHost();
        host.Write("R.xlsx", Templates.Table());
        await host.Engine.RenderExcelAsync("R.xlsx", Templates.SampleOrder(10));       // warm up

        var timer = System.Diagnostics.Stopwatch.StartNew();
        await host.Engine.RenderExcelAsync("R.xlsx", Templates.SampleOrder(1_000));

        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(2), $"took {timer.Elapsed}");
    }
}
