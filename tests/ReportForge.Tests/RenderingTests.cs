namespace AspNet.Core.ReportForge.Tests;

public sealed class RenderingTests(ReportFixture fixture) : IClassFixture<ReportFixture>
{
    private IReportEngine Engine => fixture.Engine;

    private const string InvoiceJson =
        """{"number":"INV-1","status":"Paid","lines":[{"item":"A","qty":3,"price":19.99},{"item":"B","qty":1,"price":5.00}]}""";

    [Fact]
    public async Task Typed_model_from_json_with_layout_section_and_partial()
    {
        var html = await Engine.RenderHtmlFromJsonAsync("Invoice/Invoice.cshtml", InvoiceJson);

        Assert.Contains("<h1>INV-1 Paid</h1>", html);
        Assert.Contains("Total: 64.97", html);
        Assert.Contains("<main data-start=\"view-start\">", html);
        Assert.Contains("<aside> <b>section-content</b> </aside>", html);
        Assert.Contains("local-partial", html);
    }

    [Fact]
    public async Task Typed_model_from_object()
    {
        var html = await Engine.RenderHtmlAsync("Invoice/Invoice.cshtml", new Invoice("INV-2", Status.Draft, [new("A", 2, 1.5m)]));

        Assert.Contains("INV-2 Draft", html);
        Assert.Contains("Total: 3.0", html);
    }

    [Fact]
    public async Task Layout_and_partial_can_be_referenced_by_name()
    {
        var html = await Engine.RenderHtmlAsync("ByName.cshtml");

        Assert.Contains("<main", html);
        Assert.Contains("shared-stamp", html);
    }

    [Fact]
    public async Task Dynamic_model_from_json_keeps_decimal_scale()
    {
        var html = await Engine.RenderHtmlFromJsonAsync("Dynamic.cshtml",
            """{"title":"Receipt","total":12.50,"items":[{"name":"Tea","qty":2}]}""");

        Assert.Contains("<h1>Receipt</h1>", html);
        Assert.Contains("<p>12.50</p>", html);
        Assert.Contains("<li>Tea x 2</li>", html);
    }

    [Fact]
    public async Task Dynamic_model_from_anonymous_object()
    {
        var html = await Engine.RenderHtmlAsync("Dynamic.cshtml",
            new { title = "Anon", total = 3m, items = new[] { new { name = "Bun", qty = 1 } } });

        Assert.Contains("<h1>Anon</h1>", html);
        Assert.Contains("<li>Bun x 1</li>", html);
    }

    [Fact]
    public async Task Model_values_are_html_encoded()
    {
        var html = await Engine.RenderHtmlFromJsonAsync("Dynamic.cshtml",
            """{"title":"<script>x</script>","total":0,"items":[]}""");

        Assert.DoesNotContain("<script>", html);
    }

    [Fact]
    public async Task Concurrent_renders_do_not_mix_models()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 40).Select(async i =>
            (i, html: await Engine.RenderHtmlAsync("Dynamic.cshtml",
                new { title = $"t{i}", total = i, items = Array.Empty<object>() }))));

        Assert.All(results, r => Assert.Contains($"<h1>t{r.i}</h1>", r.html));
    }

    [Fact]
    public async Task Added_and_edited_templates_are_picked_up()
    {
        fixture.Write("Live.cshtml", "version-one");
        Assert.Contains("version-one", await Engine.RenderHtmlAsync("Live.cshtml"));

        fixture.Write("Live.cshtml", "version-two");
        await AssertEventuallyRenders("Live.cshtml", "version-two");
    }

    [Fact]
    public async Task Fixing_a_broken_template_and_editing_a_layout_need_no_restart()
    {
        fixture.Write("_Layouts/_Edit.cshtml", "layout-one @RenderBody()");
        fixture.Write("Fix.cshtml", "@{ Layout = \"_Edit\"; } @Missing");
        await Assert.ThrowsAsync<ReportCompilationException>(() => Engine.RenderHtmlAsync("Fix.cshtml"));

        fixture.Write("Fix.cshtml", "@{ Layout = \"_Edit\"; } fixed");
        await AssertEventuallyRenders("Fix.cshtml", "layout-one", "fixed");

        fixture.Write("_Layouts/_Edit.cshtml", "layout-two @RenderBody()");
        await AssertEventuallyRenders("Fix.cshtml", "layout-two", "fixed");
    }

    /// <summary>File change notifications arrive asynchronously, so poll for a few seconds.</summary>
    private async Task AssertEventuallyRenders(string report, params string[] expected)
    {
        var html = "";
        for (var attempt = 0; attempt < 50; attempt++)
        {
            try { html = await Engine.RenderHtmlAsync(report); }
            catch (ReportCompilationException) { }
            if (expected.All(html.Contains)) return;
            await Task.Delay(100);
        }
        Assert.Fail($"'{report}' never rendered {string.Join(", ", expected)}. Last output: {html}");
    }

    [Fact]
    public async Task Missing_report_is_reported() =>
        await Assert.ThrowsAsync<ReportNotFoundException>(() => Engine.RenderHtmlAsync("Nope.cshtml"));

    [Fact]
    public async Task Compile_error_has_file_and_line()
    {
        fixture.Write("Bad.cshtml", "<h1>x</h1>\n<p>@Missing</p>\n");

        var ex = await Assert.ThrowsAsync<ReportCompilationException>(() => Engine.RenderHtmlAsync("Bad.cshtml"));

        var diagnostic = Assert.Single(ex.Diagnostics);
        Assert.Equal(2, diagnostic.Line);
        Assert.EndsWith("Bad.cshtml", diagnostic.File);
        Assert.Contains("Missing", diagnostic.Message);
    }

    [Fact]
    public async Task Compile_error_in_a_layout_is_reported_the_same_way()
    {
        fixture.Write("_Layouts/_Bad.cshtml", "@Missing @RenderBody()");
        fixture.Write("UsesBadLayout.cshtml", "@{ Layout = \"_Bad\"; }");

        var ex = await Assert.ThrowsAsync<ReportCompilationException>(() => Engine.RenderHtmlAsync("UsesBadLayout.cshtml"));

        Assert.Contains(ex.Diagnostics, d => d.File!.EndsWith("_Bad.cshtml"));
    }

    [Fact]
    public async Task Malformed_json_reports_its_position()
    {
        var ex = await Assert.ThrowsAsync<ReportModelException>(
            () => Engine.RenderHtmlFromJsonAsync("Dynamic.cshtml", "{\n  \"title\": }"));

        Assert.Contains("line 2", ex.Message);
    }

    [Fact]
    public async Task Wrong_model_type_is_reported() =>
        await Assert.ThrowsAsync<ReportModelException>(() => Engine.RenderHtmlAsync("Invoice/Invoice.cshtml", "text"));

    [Fact]
    public async Task Cancelled_token_stops_the_render() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Engine.RenderHtmlAsync("ByName.cshtml", cancellationToken: new CancellationToken(canceled: true)));

    [Fact]
    public async Task Traversal_is_rejected_by_the_engine() =>
        await Assert.ThrowsAsync<ReportPathException>(() => Engine.RenderHtmlAsync("../secret.cshtml"));
}
