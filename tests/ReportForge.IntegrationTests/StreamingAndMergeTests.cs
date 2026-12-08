using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AspNet.Core.ReportForge.Pdf;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Actions;

namespace AspNet.Core.ReportForge.IntegrationTests;

// One test counts the temporary files on the machine, so nothing else may be printing meanwhile.
[CollectionDefinition(nameof(StreamingAndMergeTests), DisableParallelization = true)]
public sealed class StreamingAndMergeCollection;

[Collection(nameof(StreamingAndMergeTests))]
public sealed class StreamingAndMergeTests : IAsyncLifetime
{
    private readonly PdfHost _host = new(o => { o.MaxConcurrentPdfRenders = 1; o.PdfTimeout = TimeSpan.FromSeconds(20); });
    private IReportEngine Engine => _host.Engine;

    public Task InitializeAsync()
    {
        _host.Write("Pages.cshtml", """
            <style>section { break-after: page }</style>
            @for (var i = 1; i <= (int)Model.pages; i++) { <section>sheet @i of @Model.name</section> }
            """);
        _host.Write("Ticket.cshtml", "<style>@@page { size: 80mm 120mm; margin: 4mm }</style><p>ticket @Model.name</p>");
        _host.Write("Linked.cshtml", "<a href=\"#end\">go to end</a><div id=\"end\" style=\"break-before: page\">the end</div>");
        _host.Write("Broken.cshtml", "@{ int x = \"no\"; }");
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private static int TemporaryFiles() => Directory.GetFiles(Path.GetTempPath(), "reportforge-*.pdf").Length;

    [Fact]
    public async Task Streaming_writes_the_whole_document_in_pieces_and_leaves_the_stream_open()
    {
        var destination = new RecordingStream();

        await Engine.RenderPdfToStreamAsync("Pages.cshtml", destination, new { pages = 200, name = "statement" });

        var pages = Pdf.Read(destination.ToArray());
        Assert.Equal(200, pages.Count);
        Assert.Contains("sheet200ofstatement", pages[^1].Text);
        Assert.True(destination.Writes > 1, $"one write of {destination.LargestWrite}");
        Assert.True(destination.LargestWrite <= 64 * 1024, $"largest write was {destination.LargestWrite}");
        Assert.True(destination.CanWrite);
        Assert.False(destination.UsedSynchronousWrite);
    }

    [Fact]
    public async Task Json_models_can_be_streamed()
    {
        var destination = new MemoryStream();

        await Engine.RenderPdfFromJsonToStreamAsync("Pages.cshtml", """{ "pages": 2, "name": "json" }""", destination);

        Assert.Equal(2, Pdf.Read(destination.ToArray()).Count);
    }

    [Fact]
    public async Task A_failed_render_writes_nothing()
    {
        var destination = new MemoryStream();

        await Assert.ThrowsAsync<ReportCompilationException>(() => Engine.RenderPdfToStreamAsync("Broken.cshtml", destination));
        await Assert.ThrowsAsync<ReportPdfException>(() => Engine.RenderPdfToStreamAsync("Pages.cshtml", destination,
            new { pages = 1, name = "x" }, new() { PageFormat = "B5" }));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Engine.RenderPdfToStreamAsync("Pages.cshtml",
            destination, new { pages = 1, name = "x" }, new() { WaitForSelector = "#never" }, cancel.Token));

        Assert.Equal(0, destination.Length);
    }

    [Fact]
    public async Task A_slow_reader_does_not_hold_the_only_render_slot()
    {
        var blocked = new BlockingStream();
        var slow = Engine.RenderPdfToStreamAsync("Pages.cshtml", blocked, new { pages = 1, name = "slow" });
        await blocked.FirstWrite.WaitAsync(TimeSpan.FromSeconds(30));

        var other = await Engine.RenderPdfAsync("Pages.cshtml", new { pages = 1, name = "other" })
            .WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Single(Pdf.Read(other));
        Assert.False(slow.IsCompleted);
        blocked.Release();
        await slow;
    }

    [Fact]
    public async Task Temporary_files_are_removed_after_success_failure_and_a_broken_destination()
    {
        var before = TemporaryFiles();

        await Engine.RenderPdfAsync("Pages.cshtml", new { pages = 1, name = "x" });
        await Assert.ThrowsAsync<IOException>(() =>
            Engine.RenderPdfToStreamAsync("Pages.cshtml", new FailingStream(), new { pages = 1, name = "x" }));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Engine.RenderPdfAsync(
            "Pages.cshtml", new { pages = 1, name = "x" }, new() { WaitForSelector = "#never" }, cancel.Token));

        Assert.Equal(before, TemporaryFiles());
    }

    [Fact]
    public async Task A_response_body_can_be_the_destination()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var web = builder.Build();
        web.MapGet("/{report}", (string report, CancellationToken ct) => Results.Stream(
            body => Engine.RenderPdfToStreamAsync(report, body, new { pages = 3, name = "web" }, cancellationToken: ct),
            "application/pdf"));
        await web.StartAsync();
        var address = web.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var client = new HttpClient { BaseAddress = new Uri(address) };

        var ok = await client.GetByteArrayAsync("/Pages.cshtml");
        var missing = await client.GetAsync("/Missing.cshtml");

        Assert.Equal(3, Pdf.Read(ok).Count);
        // Nothing had been sent, so the failure is still a proper error response.
        Assert.Equal(System.Net.HttpStatusCode.InternalServerError, missing.StatusCode);
    }

    [Fact]
    public async Task Merged_reports_keep_their_order_and_page_sizes()
    {
        var pdf = await Engine.RenderMergedPdfAsync(
        [
            new("Pages.cshtml", new { pages = 2, name = "alpha" }),
            new("Ticket.cshtml") { Json = """{ "name": "middle" }""" },
            new("Pages.cshtml", new { pages = 1, name = "omega" }, new() { Landscape = true }),
        ]);

        var pages = Pdf.Read(pdf);
        Assert.Equal(["sheet1ofalpha", "sheet2ofalpha", "ticketmiddle", "sheet1ofomega"], pages.Select(p => p.Text));
        Assert.Equal([(596, 842), (596, 842), (227, 340), (842, 596)], pages.Select(p => (p.Width, p.Height)), SizeComparer.Instance);
    }

    [Fact]
    public async Task Links_inside_a_part_still_point_into_that_part_after_merging()
    {
        var pdf = await Engine.RenderMergedPdfAsync([new("Linked.cshtml"), new("Linked.cshtml")]);

        using var document = PdfDocument.Open(pdf);
        var targets = document.GetPages()
            .SelectMany(p => p.GetAnnotations().Select(a => (From: p.Number, To: ((GoToAction)a.Action!).Destination.PageNumber)));
        Assert.Equal([(1, 2), (3, 4)], targets);
    }

    [Fact]
    public async Task A_bad_part_fails_the_merge_with_its_own_error()
    {
        await Assert.ThrowsAsync<ReportCompilationException>(() => Engine.RenderMergedPdfAsync(
            [new("Pages.cshtml", new { pages = 1, name = "x" }), new("Broken.cshtml")]));
        await Assert.ThrowsAsync<ArgumentException>(() => Engine.RenderMergedPdfAsync([]));
        await Assert.ThrowsAsync<ArgumentException>(() => Engine.RenderMergedPdfAsync(
            [new("Pages.cshtml", new { pages = 1 }) { Json = "{}" }]));
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("96", 1)]
    [InlineData("96px", 1)]
    [InlineData("1in", 1)]
    [InlineData("25.4mm", 1.0001)]
    [InlineData("2.54CM", 1.0001)]
    public void Lengths_are_converted_like_Playwright(string? length, double inches) =>
        Assert.Equal(inches, AspNet.Core.ReportForge.Rendering.PaperSize.Inches(length), 4);

    [Theory]
    [InlineData("ten")]
    [InlineData("1em")]
    [InlineData("NaN")]
    public async Task A_margin_that_is_not_a_length_is_reported(string margin)
    {
        var ex = await Assert.ThrowsAsync<ReportPdfException>(() => Engine.RenderPdfAsync(
            "Ticket.cshtml", new { name = "x" }, new() { Margins = PdfMargins.All(margin) }));

        Assert.Contains(margin, ex.Message);
    }

    [Fact]
    public async Task An_unknown_paper_format_is_reported()
    {
        var ex = await Assert.ThrowsAsync<ReportPdfException>(() => Engine.RenderPdfAsync(
            "Ticket.cshtml", new { name = "x" }, new() { PageFormat = "B5" }));

        Assert.Contains("B5", ex.Message);
    }

    private class RecordingStream : MemoryStream
    {
        public int Writes { get; private set; }
        public int LargestWrite { get; private set; }
        public bool UsedSynchronousWrite { get; private set; }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Writes++;
            LargestWrite = Math.Max(LargestWrite, buffer.Length);
            base.Write(buffer.ToArray(), 0, buffer.Length); // base call: not recorded as synchronous
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count)
        {
            UsedSynchronousWrite = true;
            base.Write(buffer, offset, count);
        }
    }

    private sealed class BlockingStream : MemoryStream
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task FirstWrite => _started.Task;
        public void Release() => _released.SetResult();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _started.TrySetResult();
            await _released.Task;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    private sealed class FailingStream : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new IOException("connection reset");

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            throw new IOException("connection reset");
    }
}
