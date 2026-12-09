using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using AspNet.Core.ReportForge.Pdf;

namespace AspNet.Core.ReportForge.Gotenberg.Tests;

/// <summary>What is sent, and how answers are treated. Needs no server.</summary>
public sealed class RequestTests
{
    private sealed class FakeServer : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Answer { get; set; } = "%PDF-fake";
        public TimeSpan Delay { get; set; }
        public string Body { get; private set; } = "";
        public HttpRequestMessage? Request { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = await request.Content!.ReadAsStringAsync(ct);
            await Task.Delay(Delay, ct);
            return new HttpResponseMessage(Status) { Content = new StringContent(Answer) };
        }
    }

    private static Task<ReportHost> Start(FakeServer server, Action<GotenbergPdfOptions>? options = null,
        Action<ReportForgeOptions>? configure = null) => ReportHost.StartAsync(null, configure, forge =>
    {
        forge.AddGotenbergPdfConverter("http://gotenberg.invalid:3000", options);
        forge.Services.AddHttpClient("GotenbergPdfConverter").ConfigurePrimaryHttpMessageHandler(() => server);
    });

    private static string? Field(FakeServer server, string name) =>
        Regex.Match(server.Body, $"name={name}\r\n\r\n(?<value>[^\r]*)\r\n") is { Success: true } m ? m.Groups["value"].Value : null;

    private static string[] Files(FakeServer server) =>
        Regex.Matches(server.Body, "name=files; filename=(?<name>[^;\r]+)").Select(m => m.Groups["name"].Value).ToArray();

    [Fact]
    public async Task Local_files_are_uploaded_under_flat_names_and_referred_to_by_them()
    {
        var server = new FakeServer();
        await using var host = await Start(server);
        host.Write("A/A.cshtml", """
            <!DOCTYPE html><html><head><link rel="stylesheet" href="A.css"></head>
            <body><img src="/_Assets/company-logo.svg"><img src="../_Assets/company-logo.svg">
            <img src="https://elsewhere.test/x.png"><img src="missing.png"><script src="chart.js"></script></body></html>
            """);
        host.Write("A/A.css", "@font-face { font-family: b; src: url('/_Fonts/NotoSansBengali-Regular.woff2'); }");
        host.Write("A/chart.js", "// chart");

        var pdf = await host.Engine.RenderPdfAsync("A/A.cshtml");

        Assert.Equal("%PDF-fake", Encoding.ASCII.GetString(pdf));
        // Once each, however often referred to.
        Assert.Equal([".html", ".js", ".svg", ".woff2"], Files(server).Select(Path.GetExtension).Order());
        Assert.Contains("url(asset", server.Body);
        Assert.Equal(2, Regex.Matches(server.Body, "<img src=\"asset\\d\\.svg\">").Count);
        Assert.Contains("<script src=\"asset", server.Body);
        Assert.Contains("https://elsewhere.test/x.png", server.Body);
        Assert.Contains("src=\"missing.png\"", server.Body);
        Assert.Equal("http://gotenberg.invalid:3000/forms/chromium/convert/html", server.Request!.RequestUri!.ToString());
        Assert.Null(server.Request.Headers.Authorization);
    }

    [Fact]
    public async Task Unquoted_addresses_and_posters_are_uploaded_too()
    {
        var server = new FakeServer();
        await using var host = await Start(server);
        host.Write("U/U.cshtml", """
            <html><head><link rel=stylesheet href=U.css></head>
            <body><img src=a.svg><video poster="b.svg"></video><img alt="not src=c.svg here" src='d.svg'></body></html>
            """);
        host.Write("U/U.css", "p { color: red }");
        foreach (var name in new[] { "a", "b", "c", "d" }) host.Write($"U/{name}.svg", $"<svg id='{name}'/>");

        await host.Engine.RenderPdfAsync("U/U.cshtml");

        Assert.Equal(4, Files(server).Length); // the document and a, b, d
        Assert.Contains("color: red", server.Body);
        Assert.Contains("<img src=\"asset1.svg\">", server.Body);
        Assert.Contains("poster=\"asset", server.Body);
        Assert.Contains("alt=\"not src=c.svg here\"", server.Body);
    }

    private sealed class Warnings : ILoggerProvider, ILogger
    {
        public List<string> Messages { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format)
        {
            if (IsEnabled(level)) Messages.Add(format(state, ex));
        }
        public void Dispose() { }
    }

    [Fact]
    public async Task A_host_the_policy_cannot_express_is_reported_not_silently_dropped()
    {
        var server = new FakeServer();
        var warnings = new Warnings();
        await using var host = await ReportHost.StartAsync(null, o =>
        {
            o.AllowedHosts.Add("my_files.internal");
            o.AllowedHosts.Add("cdn.example");
            o.AllowedHosts.Add("[::1]");
        }, forge =>
        {
            forge.AddGotenbergPdfConverter("http://gotenberg.invalid:3000");
            forge.Services.AddHttpClient("GotenbergPdfConverter").ConfigurePrimaryHttpMessageHandler(() => server);
            forge.Services.AddLogging(logging => logging.AddProvider(warnings));
        });
        host.Write("H.cshtml", "<p>h</p>");

        await host.Engine.RenderPdfAsync("H.cshtml");

        Assert.Contains(warnings.Messages, m => m.Contains("my_files.internal"));
        Assert.Contains("https://cdn.example:*", server.Body);
        Assert.DoesNotContain("my_files", server.Body);
        Assert.Contains(warnings.Messages, m => m.Contains("[::1]"));
        Assert.DoesNotContain("[::1]", server.Body);
    }

    [Fact]
    public async Task Scripts_are_refused_unless_the_server_is_set_up_for_them()
    {
        var server = new FakeServer();
        await using var host = await Start(server);
        host.Write("S.cshtml", "<p>s</p>");

        var ex = await Assert.ThrowsAsync<ReportPdfException>(
            () => host.Engine.RenderPdfAsync("S.cshtml", options: new PdfRenderOptions { EnableJavaScript = true }));

        Assert.Contains("AllowJavaScript", ex.Message);
        Assert.Null(server.Request); // nothing was sent
    }

    [Fact]
    public async Task Page_settings_and_credentials_are_sent()
    {
        var server = new FakeServer();
        await using var host = await Start(server, o => { o.Username = "reports"; o.Password = "test-only"; });
        host.Write("B.cshtml", "<p>b</p>");

        await host.Engine.RenderPdfAsync("B.cshtml", options: new PdfRenderOptions
        {
            PageFormat = "A5", Landscape = true, Margins = PdfMargins.All("1in"), PdfA = "PDF/A-2b",
            HeaderHtml = "<span>head</span>", WaitForSelector = "p",
        });

        Assert.Equal(("5.83", "8.27", "true", "1", "PDF/A-2b", "p"), (Field(server, "paperWidth"), Field(server, "paperHeight"),
            Field(server, "landscape"), Field(server, "marginLeft"), Field(server, "pdfa"), Field(server, "waitForSelector")));
        Assert.Equal(("true", "true", "false"),
            (Field(server, "preferCssPageSize"), Field(server, "printBackground"), Field(server, "skipNetworkIdleEvent")));
        Assert.Contains("header.html", Files(server));
        Assert.DoesNotContain("footer.html", Files(server));
        Assert.Equal("Basic " + Convert.ToBase64String("reports:test-only"u8), server.Request!.Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task The_document_carries_its_own_script_and_network_rules()
    {
        var server = new FakeServer();
        await using var host = await Start(server, o => o.AllowJavaScript = true,
            configure: o => { o.AllowedHosts.Add("cdn.example.test"); o.AllowedHosts.Add("bad host; script-src *"); });
        host.Write("C.cshtml", "<!DOCTYPE html><html><body>c</body></html>");

        await host.Engine.RenderPdfAsync("C.cshtml");
        var withoutScripts = server.Body;
        await host.Engine.RenderPdfAsync("C.cshtml", options: new PdfRenderOptions { EnableJavaScript = true });

        Assert.Matches("<!DOCTYPE html><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\"", withoutScripts);
        Assert.Contains("script-src &#39;none&#39;", withoutScripts);
        Assert.Contains("http://cdn.example.test:* https://cdn.example.test:*", withoutScripts);
        Assert.DoesNotContain("bad host", withoutScripts);
        Assert.DoesNotContain("script-src &#39;none&#39;", server.Body);
    }

    [Fact]
    public async Task The_header_and_footer_carry_the_same_rules_as_the_document()
    {
        var server = new FakeServer();
        await using var host = await Start(server, configure: o => o.AllowedHosts.Add("cdn.example.test"));
        host.Write("H.cshtml", "<!DOCTYPE html><html><body>h</body></html>");

        await host.Engine.RenderPdfAsync("H.cshtml", options: new PdfRenderOptions
        {
            HeaderHtml = "<span>head</span><script>x()</script>", FooterHtml = "<span>foot</span>",
        });

        var parts = Regex.Split(server.Body, "(?=Content-Disposition)").Where(p => p.Contains("header.html") || p.Contains("footer.html")).ToArray();
        Assert.Equal(2, parts.Length);
        Assert.All(parts, p =>
        {
            Assert.Contains("Content-Security-Policy", p);
            Assert.Contains("script-src &#39;none&#39;", p);
            Assert.Contains("cdn.example.test", p);
        });
    }

    // A refresh navigates the page, and a Content Security Policy cannot stop navigation. Such a document is
    // refused before anything is sent, rather than printing whatever the target answers.
    [Theory]
    [InlineData("<p>x</p><meta http-equiv=\"refresh\" content=\"0;url=http://169.254.169.254/latest/meta-data/\">")]
    [InlineData("<html><head><META HTTP-EQUIV=\"REFRESH\" CONTENT=\"0; URL=http://evil.test/\"></head><body>b</body></html>")]
    [InlineData("<meta http-equiv='refresh' content='0;url=https://evil.test/x'>")]
    [InlineData("<meta http-equiv=refresh content=0;url=http://evil.test/>")]
    [InlineData("<body><p>text</p><meta http-equiv=\"refresh\" content=\"5; http://evil.test/\"></body>")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0;url='http://evil.test/'\">")]
    [InlineData("<meta content=\"0;url=http://evil.test/\" http-equiv=\"refresh\" >")]
    [InlineData("<meta http-equiv=\"re&#102;resh\" content=\"0;url=http://evil.test/\">")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0;url=//evil.test/\">")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0;url=file:///etc/passwd\">")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0;url=/local/path\">")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0;url=http://evil.test/\" data-x=\">\">")]
    public async Task A_meta_refresh_to_anywhere_not_allowed_refuses_the_render(string markup)
    {
        var server = new FakeServer();
        await using var host = await Start(server, configure: o => o.AllowedHosts.Add("cdn.example.test"));
        host.Write("M.cshtml", markup);

        var ex = await Assert.ThrowsAsync<ReportPdfException>(() => host.Engine.RenderPdfAsync("M.cshtml"));

        Assert.Contains("refresh", ex.Message);
        Assert.Contains("M.cshtml", ex.Message);
        Assert.Null(server.Request); // nothing was sent
    }

    [Theory]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0;url=http://cdn.example.test/page\">")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"30\">")]
    [InlineData("<meta http-equiv=\"content-type\" content=\"text/html\"><meta name=\"refresh\" content=\"0;url=http://evil.test/\">")]
    [InlineData("<p>&lt;meta http-equiv=\"refresh\" content=\"0;url=http://evil.test/\"&gt;</p>")]
    public async Task Other_meta_tags_and_a_refresh_to_an_allowed_host_are_left_alone(string markup)
    {
        var server = new FakeServer();
        await using var host = await Start(server, configure: o => o.AllowedHosts.Add("cdn.example.test"));
        host.Write("M.cshtml", markup);

        await host.Engine.RenderPdfAsync("M.cshtml");

        Assert.NotNull(server.Request);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_meta_refresh_in_a_header_or_footer_refuses_the_render_too(bool header)
    {
        var server = new FakeServer();
        await using var host = await Start(server);
        host.Write("M.cshtml", "<p>m</p>");
        const string Refresh = "<meta http-equiv=\"refresh\" content=\"0;url=http://evil.test/\">";

        var ex = await Assert.ThrowsAsync<ReportPdfException>(() => host.Engine.RenderPdfAsync("M.cshtml", options: new PdfRenderOptions
        {
            HeaderHtml = header ? Refresh : null,
            FooterHtml = header ? null : Refresh,
        }));

        Assert.Contains(header ? "header" : "footer", ex.Message);
        Assert.Null(server.Request);
    }

    private sealed class CapturingBuilder(IServiceProvider services) : HttpMessageHandlerBuilder
    {
        public override string? Name { get; set; } = "GotenbergPdfConverter";
        public override HttpMessageHandler PrimaryHandler { get; set; } = null!;
        public override IList<DelegatingHandler> AdditionalHandlers { get; } = [];
        public override IServiceProvider Services { get; } = services;
        public override HttpMessageHandler Build() => PrimaryHandler;
    }

    [Fact]
    public async Task The_http_client_does_not_keep_connections_for_ever()
    {
        await using var host = await ReportHost.StartAsync(null, null, forge => forge.AddGotenbergPdfConverter("http://gotenberg.invalid:3000"));
        var builder = new CapturingBuilder(host.Services);

        foreach (var action in host.Services.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>()
                     .Get("GotenbergPdfConverter").HttpMessageHandlerBuilderActions)
            action(builder);

        var primary = Assert.IsType<SocketsHttpHandler>(builder.PrimaryHandler);
        Assert.False(primary.AllowAutoRedirect);
        // A connection kept for ever would not follow the server to a new address.
        Assert.InRange(primary.PooledConnectionLifetime, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(15));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "password")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "api-timeout")]
    [InlineData(HttpStatusCode.Redirect, "302")]
    public async Task A_refusal_is_explained_and_writes_nothing(HttpStatusCode status, string expected)
    {
        var server = new FakeServer { Status = status, Answer = new string('e', 5000) };
        await using var host = await Start(server);
        host.Write("D.cshtml", "<p>d</p>");
        var destination = new MemoryStream();

        var ex = await Assert.ThrowsAsync<ReportPdfException>(() => host.Engine.RenderPdfToStreamAsync("D.cshtml", destination));

        Assert.Contains(expected, ex.Message);
        Assert.True(ex.Message.Length < 500);
        Assert.Equal(0, destination.Length);
    }

    [Fact]
    public async Task A_slow_server_times_out_but_cancelling_stays_a_cancellation()
    {
        var server = new FakeServer { Delay = TimeSpan.FromSeconds(30) };
        await using var host = await Start(server);
        host.Write("E.cshtml", "<p>e</p>");

        var ex = await Assert.ThrowsAsync<ReportPdfException>(() => host.Engine.RenderPdfAsync("E.cshtml",
            options: new PdfRenderOptions { Timeout = TimeSpan.FromMilliseconds(200) }));
        using var cancel = new CancellationTokenSource(200);

        Assert.Contains("did not finish", ex.Message);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.Engine.RenderPdfAsync("E.cshtml", cancellationToken: cancel.Token));
    }

    [Fact]
    public async Task Archival_output_is_refused_where_it_cannot_be_kept()
    {
        await using var chromium = await ReportHost.StartAsync(null);
        chromium.Write("F.cshtml", "<p>f</p>");
        var archival = new PdfRenderOptions { PdfA = "PDF/A-2b" };

        var ex = await Assert.ThrowsAsync<ReportPdfException>(() => chromium.Engine.RenderPdfAsync("F.cshtml", options: archival));
        Assert.Contains("Gotenberg", ex.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => chromium.Engine.RenderMergedPdfAsync(
            [new("F.cshtml", Options: archival), new("F.cshtml")]));
    }
}
