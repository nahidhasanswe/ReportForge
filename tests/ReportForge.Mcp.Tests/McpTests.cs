using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AspNet.Core.ReportForge.Mcp.Tests;

internal sealed class McpHost : IAsyncDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("reportforge-mcp-");
    private WebApplication _app = null!;

    public string Url { get; private set; } = "";

    public string Reports => Path.Combine(_temp.FullName, "Reports");

    public static async Task<McpHost> StartAsync(string environment = "Development", bool writes = false, bool allowWritesOption = true)
    {
        var host = new McpHost();
        var reports = Directory.CreateDirectory(Path.Combine(host._temp.FullName, "Reports", "_Layouts")).Parent!.FullName;
        File.WriteAllText(Path.Combine(reports, "Two.cshtml"),
            "<p>first @Model.Word</p><p style=\"break-before:page\">second</p>");
        File.WriteAllText(Path.Combine(reports, "Two.sample.json"), """{ "Word": "SAMPLE" }""");
        File.WriteAllText(Path.Combine(reports, "_Layouts", "_L.cshtml"), "@RenderBody()");
        using (var book = new ClosedXML.Excel.XLWorkbook())
        {
            var sheet = book.AddWorksheet("Sales");
            sheet.Cell("A1").Value = "Report for {{Customer}}";
            sheet.Cell("A2").Value = "{{#Items}}";
            sheet.Cell("A3").Value = "{{Items.Name}}"; sheet.Cell("B3").Value = "{{Items.Qty}}";
            sheet.Cell("C3").FormulaA1 = "B3*2";
            sheet.Cell("A4").Value = "{{/Items}}";
            book.SaveAs(Path.Combine(reports, "Orders.xlsx"));
        }
        File.WriteAllText(Path.Combine(reports, "Orders.sample.json"),
            """{ "Customer": "Ada", "Items": [ { "Name": "Pen", "Qty": 3 }, { "Name": "Ink", "Qty": 1 } ] }""");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(McpHost).Assembly.GetName().Name,
            ContentRootPath = host._temp.FullName,
            EnvironmentName = environment,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddReportForge(o => o.StudioAllowEditing = writes).AddPlaywrightPdfConverter().AddExcelReports().AddReportForgeMcp(o => o.AllowWrites = writes && allowWritesOption);
        var app = host._app = builder.Build();
        app.MapReportForgeMcp();
        app.MapMcp("/applications-own-mcp"); // as an application with its own MCP server might
        await app.StartAsync();
        host.Url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return host;
    }

    public Task<McpClient> ConnectAsync(string path = "/report-mcp") => McpClient.CreateAsync(new HttpClientTransport(
        new HttpClientTransportOptions { Endpoint = new Uri(Url + path), TransportMode = HttpTransportMode.StreamableHttp }));

    public async Task<HttpStatusCode> Probe(string? origin = null, string? hostName = null, string? header = null, string? fetchSite = null)
    {
        using var client = new HttpClient();
        var request = new HttpRequestMessage(HttpMethod.Post, Url + "/report-mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Accept", "application/json, text/event-stream");
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (hostName is not null) request.Headers.Host = hostName;
        if (fetchSite is not null) request.Headers.Add("Sec-Fetch-Site", fetchSite);
        if (header is not null) request.Headers.TryAddWithoutValidation(header, "203.0.113.9");
        return (await client.SendAsync(request)).StatusCode;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _temp.Delete(recursive: true);
    }
}

public sealed class McpTests
{
    private static async Task<(bool Failed, string Text)> Call(McpClient client, string tool, Dictionary<string, object?>? arguments = null)
    {
        var result = await client.CallToolAsync(tool, arguments);
        return (result.IsError == true, string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
    }

    [Fact]
    public async Task An_assistant_can_list_render_and_verify()
    {
        await using var host = await McpHost.StartAsync();
        await using var client = await host.ConnectAsync();

        var tools = (await client.ListToolsAsync()).Select(t => t.Name).Order();
        var list = await Call(client, "list_reports");
        var html = await Call(client, "render_html", new() { ["report"] = "Two.cshtml", ["json"] = """{ "Word": "GIVEN" }""" });
        var pdf = await Call(client, "render_pdf", new() { ["report"] = "Two.cshtml" });
        var verify = await Call(client, "verify_reports");

        Assert.Equal(["edit_excel_cells", "list_reports", "read_excel_template", "render_excel", "render_html", "render_pdf", "upload_excel_template", "verify_reports"], tools);
        Assert.Contains("Two.cshtml", list.Text);
        Assert.Contains("first GIVEN", html.Text);
        Assert.Contains("\"pageCount\":2", pdf.Text);
        Assert.Contains("first SAMPLE", pdf.Text);
        Assert.Contains("\"widthMm\":210", pdf.Text);
        Assert.StartsWith("2 of 2", verify.Text);
    }

    [Fact]
    public async Task An_assistant_can_list_and_render_an_Excel_report_as_a_description()
    {
        await using var host = await McpHost.StartAsync();
        await using var client = await host.ConnectAsync();

        var list = await Call(client, "list_reports");
        var excel = await Call(client, "render_excel", new() { ["report"] = "Orders.xlsx" });
        var given = await Call(client, "render_excel", new() { ["report"] = "Orders.xlsx", ["json"] = """{ "Customer": "Grace", "Items": [] }""" });

        Assert.Contains("\"format\":\"excel\"", list.Text);
        Assert.False(excel.Failed, excel.Text);
        Assert.Contains("Report for Ada", excel.Text);
        Assert.Contains("Pen", excel.Text);
        Assert.Contains("=B3*2", excel.Text);                       // formulas as written, not calculated
        Assert.Contains("\"sheetCount\":1", excel.Text);
        Assert.DoesNotContain("UEs", excel.Text);                  // no base64 of a zip ("PK")
        Assert.Contains("Report for Grace", given.Text);
    }

    [Fact]
    public async Task Each_render_tool_refuses_the_other_kind_of_report_and_says_which_to_use()
    {
        await using var host = await McpHost.StartAsync();
        await using var client = await host.ConnectAsync();

        var html = await Call(client, "render_html", new() { ["report"] = "Orders.xlsx" });
        var pdf = await Call(client, "render_pdf", new() { ["report"] = "Orders.xlsx" });
        var excel = await Call(client, "render_excel", new() { ["report"] = "Two.cshtml" });

        Assert.True(html.Failed);
        Assert.Contains("render_excel", html.Text);
        Assert.True(pdf.Failed);
        Assert.Contains("render_excel", pdf.Text);
        Assert.True(excel.Failed);
        Assert.Contains("not an Excel report", excel.Text);
    }

    [Fact]
    public async Task Errors_say_what_is_wrong_and_only_listed_reports_render()
    {
        await using var host = await McpHost.StartAsync();
        await using var client = await host.ConnectAsync();

        var wrongData = await Call(client, "render_html", new() { ["report"] = "Two.cshtml", ["json"] = "{}" });
        var layout = await Call(client, "render_html", new() { ["report"] = "_Layouts/_L.cshtml" });
        var outside = await Call(client, "render_pdf", new() { ["report"] = "../Two.cshtml" });

        Assert.True(wrongData.Failed);
        Assert.Contains("Word", wrongData.Text);
        Assert.True(layout.Failed);
        Assert.Contains("no report", layout.Text);
        Assert.True(outside.Failed);
    }

    [Fact]
    public async Task The_tools_do_nothing_through_another_endpoint()
    {
        await using var host = await McpHost.StartAsync();
        await using var client = await host.ConnectAsync("/applications-own-mcp");

        foreach (var tool in new[] { "list_reports", "verify_reports" })
        {
            var result = await Call(client, tool);
            Assert.True(result.Failed);
            Assert.Contains("MapReportForgeMcp", result.Text);
        }
    }

    [Fact]
    public async Task Only_local_development_requests_are_answered()
    {
        await using var development = await McpHost.StartAsync();
        await using var production = await McpHost.StartAsync("Production");

        Assert.Equal(HttpStatusCode.OK, await development.Probe());
        Assert.Equal(HttpStatusCode.OK, await development.Probe(origin: development.Url));
        Assert.Equal(HttpStatusCode.Forbidden, await development.Probe(origin: "https://attacker.test"));
        Assert.Equal(HttpStatusCode.Forbidden, await development.Probe(origin: "http://localhost:1"));
        Assert.Equal(HttpStatusCode.Forbidden, await development.Probe(hostName: "attacker.test"));
        Assert.Equal(HttpStatusCode.Forbidden, await development.Probe(fetchSite: "cross-site"));
        Assert.Equal(HttpStatusCode.Forbidden, await development.Probe(fetchSite: "same-site"));
        Assert.Equal(HttpStatusCode.OK, await development.Probe(fetchSite: "same-origin"));
        Assert.Equal(HttpStatusCode.OK, await development.Probe(header: "X-Original-For"));
        foreach (var header in new[] { "X-Original-Prefix", "X-Original-Host", "X-Forwarded-For", "Forwarded", "X-Real-IP", "Via", "X-Forwarded-Port", "X-Original-Proto" })
            Assert.Equal(HttpStatusCode.Forbidden, await development.Probe(header: header));
        Assert.Equal(HttpStatusCode.Forbidden, await production.Probe());
    }
}
