using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace AspNet.Core.ReportForge.IntegrationTests;

public sealed class StudioApiTests : IAsyncLifetime
{
    private StudioHost _host = null!;
    private HttpClient Client => _host.Client;

    public async Task InitializeAsync() => _host = await StudioHost.StartAsync();
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    [Fact]
    public async Task Serves_the_page_and_lists_reports()
    {
        var page = await Client.GetStringAsync("");
        var reports = await Client.GetFromJsonAsync<JsonElement>("api/reports");

        Assert.Contains("content=\"/report-studio/\"", page);
        Assert.Equal(["Plain.cshtml", "Sales/Order.cshtml"],
            reports.EnumerateArray().Select(r => r.GetProperty("relativePath").GetString()));
    }

    [Fact]
    public async Task Html_preview_points_assets_at_the_studio()
    {
        var response = await _host.PostAsync("api/render", new { report = "Sales/Order.cshtml", json = """{"number":"B-2"}""", format = "html" });
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Order B-2", html);
        Assert.Contains("<base href=\"/report-studio/assets/Sales/\">", html);
        Assert.Contains("href=\"/report-studio/assets/_Assets/base.css\"", html);
        Assert.Contains("src=\"/report-studio/assets/_Assets/dot.svg\"", html);
        Assert.Contains("href=\"//example.com/x\"", html);
        Assert.Contains("script-src &#39;none&#39;", html);
    }

    [Fact]
    public async Task Pdf_preview_returns_a_pdf()
    {
        var response = await _host.PostAsync("api/render", new { report = "Sales/Order.cshtml", json = """{"number":"B-2"}""", format = "pdf" });

        Assert.Equal("application/pdf", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("OrderB-2", Pdf.Read(await response.Content.ReadAsByteArrayAsync())[0].Text);
    }

    [Theory]
    [InlineData("Sales/Order.cshtml", "{ not json", "model")]
    [InlineData("Sales/Order.cshtml", "{}", "runtime")]
    public async Task Render_problems_are_described(string report, string json, string type)
    {
        var response = await _host.PostAsync("api/render", new { report, json, format = "html" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(type, (await Json(response)).GetProperty("type").GetString());
    }

    [Fact]
    public async Task Outside_Development_a_runtime_error_does_not_reveal_its_detail()
    {
        await using var production = await StudioHost.StartAsync("Production", requirePolicy: true);
        production.Client.DefaultRequestHeaders.Add("X-Role", "admin");
        production.Write("Boom.cshtml", "@{ throw new InvalidOperationException(\"secret-detail\"); }");
        await using var development = await StudioHost.StartAsync();
        development.Write("Boom.cshtml", "@{ throw new InvalidOperationException(\"secret-detail\"); }");

        var hidden = await production.PostAsync("api/render", new { report = "Boom.cshtml", format = "html" });
        var shown = await development.PostAsync("api/render", new { report = "Boom.cshtml", format = "html" });

        Assert.Equal("runtime", (await Json(hidden)).GetProperty("type").GetString());
        Assert.DoesNotContain("secret-detail", await hidden.Content.ReadAsStringAsync());
        Assert.Contains("secret-detail", await shown.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Compile_errors_give_a_short_file_name_and_line()
    {
        _host.Write("Bad.cshtml", "<p>\n@Missing\n</p>");

        var error = await Json(await _host.PostAsync("api/render", new { report = "Bad.cshtml", format = "html" }));

        var diagnostic = error.GetProperty("diagnostics")[0];
        Assert.Equal("Bad.cshtml", diagnostic.GetProperty("file").GetString());
        Assert.Equal(2, diagnostic.GetProperty("line").GetInt32());
    }

    [Theory]
    [InlineData("_Layouts/_Hidden.cshtml")]
    [InlineData("../Reports/Plain.cshtml")]
    [InlineData("Nope.cshtml")]
    public async Task Only_listed_reports_can_be_used(string report)
    {
        var render = await _host.PostAsync("api/render", new { report, format = "html" });
        var save = await _host.PostAsync("api/save-sample", new { report, json = "{}" });
        var sample = await Client.GetAsync("api/sample?report=" + Uri.EscapeDataString(report));

        Assert.All([render, save, sample], r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
    }

    [Fact]
    public async Task Sample_is_read_created_and_updated()
    {
        var before = await Client.GetFromJsonAsync<JsonElement>("api/sample?report=Plain.cshtml");
        var saved = await _host.PostAsync("api/save-sample", new { report = "Plain.cshtml", json = """{"a":1}""" });
        var after = await Client.GetFromJsonAsync<JsonElement>("api/sample?report=Plain.cshtml");

        Assert.Equal(JsonValueKind.Null, before.GetProperty("json").ValueKind);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal("""{"a":1}""", after.GetProperty("json").GetString());
        Assert.Equal("""{"a":1}""", File.ReadAllText(Path.Combine(_host.Root, "Plain.sample.json")));
        Assert.Empty(Directory.GetFiles(_host.Root, "*.tmp"));
    }

    [Fact]
    public async Task Saving_a_sample_is_logged_with_the_user_and_path()
    {
        await _host.PostAsync("api/save-sample", new { report = "Plain.cshtml", json = """{"a":1}""" });

        Assert.Contains(_host.Logs, line => line.StartsWith("Information:") && line.Contains("anonymous")
            && line.Contains("saved") && line.Contains("Plain.sample.json"));
    }

    [Fact]
    public async Task A_sample_changed_on_disk_is_not_overwritten_unseen()
    {
        var file = Path.Combine(_host.Root, "Sales", "Order.sample.json");
        var read = await Client.GetFromJsonAsync<JsonElement>("api/sample?report=Sales%2FOrder.cshtml");
        var version = read.TryGetProperty("version", out var v) ? v.GetString() : null;
        File.WriteAllText(file, """{"number":"THEIRS"}""");

        var stale = await _host.PostAsync("api/save-sample", new { report = "Sales/Order.cshtml", json = "{}", version });

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("""{"number":"THEIRS"}""", File.ReadAllText(file));
        var current = (await stale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetString();
        var again = await _host.PostAsync("api/save-sample", new { report = "Sales/Order.cshtml", json = "{}", version = current });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal("{}", File.ReadAllText(file));
    }

    [Fact]
    public async Task Saving_keeps_characters_that_only_look_like_line_breaks()
    {
        var file = Path.Combine(_host.Root, "Plain.sample.json");
        File.WriteAllText(file, "{\n}\n");
        var read = await Client.GetFromJsonAsync<JsonElement>("api/sample?report=Plain.cshtml");
        const string text = "{\n  \"a\": \"one\u2028two\u0085three\u000C\"\n}\n";

        await _host.PostAsync("api/save-sample", new { report = "Plain.cshtml", json = text.Replace("\u000C", ""),
            version = read.GetProperty("version").GetString() });

        Assert.Equal(text.Replace("\u000C", ""), File.ReadAllText(file));
    }

    [Fact]
    public async Task A_sample_that_is_not_utf8_is_not_opened_for_editing()
    {
        var file = Path.Combine(_host.Root, "Plain.sample.json");
        byte[] latin1 = [.. "{\"a\":\"caf"u8, 0xE9, .. "\"}"u8];
        File.WriteAllBytes(file, latin1);

        var response = await Client.GetAsync("api/sample?report=Plain.cshtml");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("UTF-8", await response.Content.ReadAsStringAsync());
        Assert.Equal(latin1, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task A_utf16_sample_opens_and_is_saved_as_utf8()
    {
        var file = Path.Combine(_host.Root, "Plain.sample.json");
        File.WriteAllText(file, """{"a":"caf\u00e9"}""", System.Text.Encoding.Unicode);

        var read = await Client.GetFromJsonAsync<JsonElement>("api/sample?report=Plain.cshtml");
        await _host.PostAsync("api/save-sample", new { report = "Plain.cshtml", json = read.GetProperty("json").GetString(),
            version = read.GetProperty("version").GetString() });

        Assert.Equal("""{"a":"caf\u00e9"}""", read.GetProperty("json").GetString());
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes("""{"a":"caf\u00e9"}"""), File.ReadAllBytes(file));
    }

    [Fact]
    public async Task A_utf16_sample_keeps_its_windows_line_endings()
    {
        var file = Path.Combine(_host.Root, "Plain.sample.json");
        File.WriteAllText(file, "{\r\n  \"a\": 1\r\n}", System.Text.Encoding.Unicode);
        var read = await Client.GetFromJsonAsync<JsonElement>("api/sample?report=Plain.cshtml");

        await _host.PostAsync("api/save-sample", new { report = "Plain.cshtml", json = "{\n  \"a\": 2\n}",
            version = read.GetProperty("version").GetString() });

        Assert.Equal("{\r\n  \"a\": 2\r\n}", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)));
    }

    [Fact]
    public async Task Invalid_json_is_not_saved()
    {
        var response = await _host.PostAsync("api/save-sample", new { report = "Sales/Order.cshtml", json = "{ nope" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("A-1", File.ReadAllText(Path.Combine(_host.Root, "Sales", "Order.sample.json")));
    }

    [Fact]
    public async Task A_sample_linked_outside_the_folder_is_not_overwritten()
    {
        if (OperatingSystem.IsWindows()) return;
        var outside = Path.GetTempFileName();
        try
        {
            File.CreateSymbolicLink(Path.Combine(_host.Root, "Plain.sample.json"), outside);

            var response = await _host.PostAsync("api/save-sample", new { report = "Plain.cshtml", json = "{}" });

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("", File.ReadAllText(outside));
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public async Task Writes_from_another_site_are_rejected()
    {
        var body = new { report = "Plain.cshtml", json = "{}" };

        var noHeader = await _host.PostAsync("api/save-sample", body, header: false);
        var foreign = await _host.PostAsync("api/save-sample", body, origin: "https://evil.example");
        var own = await _host.PostAsync("api/save-sample", body, origin: _host.Url);

        Assert.Equal(HttpStatusCode.Forbidden, noHeader.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
    }

    [Fact]
    public async Task A_foreign_host_name_is_rejected_without_a_policy()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "api/reports");
        request.Headers.Host = "rebound.example";

        Assert.Equal(HttpStatusCode.Forbidden, (await Client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Assets_are_served_safely()
    {
        var css = await Client.GetAsync("assets/_Assets/base.css");

        Assert.Contains("url(/report-studio/assets/_Assets/dot.svg)", await css.Content.ReadAsStringAsync());
        Assert.Equal("sandbox", css.Headers.GetValues("Content-Security-Policy").Single());
        foreach (var path in new[] { "assets/Plain.cshtml", "assets/Sales/Order.sample.json", "assets/..%2F..%2Fsecret.css", "assets/missing.css" })
            Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Changes_are_streamed_and_shutdown_is_not_delayed()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var response = await Client.GetAsync("api/watch", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(": connected", await reader.ReadLineAsync(timeout.Token));

        _host.Write("Added.cshtml", "x");
        string? line;
        do line = await reader.ReadLineAsync(timeout.Token);
        while (line is not null && !(line.StartsWith("data:") && line.Contains("Added.cshtml")));
        Assert.NotNull(line);

        await _host.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Works_under_a_path_base()
    {
        await using var host = await StudioHost.StartAsync(pathBase: "/apps/billing");

        var page = await host.Client.GetStringAsync("");
        var html = await (await host.PostAsync("api/render", new { report = "Sales/Order.cshtml", json = """{"number":1}""" })).Content.ReadAsStringAsync();

        Assert.Contains("content=\"/apps/billing/report-studio/\"", page);
        Assert.Contains("/apps/billing/report-studio/assets/_Assets/base.css", html);
    }
}

public sealed class StudioAuthorizationTests
{
    private static readonly string[] ReadPaths =
        ["", "api/reports", "api/sample?report=Plain.cshtml", "api/watch", "assets/_Assets/base.css"];

    private static async Task<List<HttpStatusCode>> CallEverything(StudioHost host, string? role)
    {
        host.Client.DefaultRequestHeaders.Remove("X-Role");
        if (role is not null) host.Client.DefaultRequestHeaders.Add("X-Role", role);

        var codes = new List<HttpStatusCode>();
        foreach (var path in ReadPaths)
            codes.Add((await host.Client.GetAsync(path, HttpCompletionOption.ResponseHeadersRead)).StatusCode);
        codes.Add((await host.PostAsync("api/render", new { report = "Plain.cshtml" })).StatusCode);
        codes.Add((await host.PostAsync("api/save-sample", new { report = "Plain.cshtml", json = "{}" })).StatusCode);
        return codes;
    }

    [Fact]
    public async Task Outside_development_every_endpoint_is_closed_without_a_policy()
    {
        await using var host = await StudioHost.StartAsync("Production");

        Assert.All(await CallEverything(host, "admin"), code => Assert.Equal(HttpStatusCode.Forbidden, code));
        Assert.False(File.Exists(Path.Combine(host.Root, "Plain.sample.json")));
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("reader", HttpStatusCode.Forbidden)]
    [InlineData("admin", HttpStatusCode.OK)]
    public async Task A_policy_governs_every_endpoint(string? role, HttpStatusCode expected)
    {
        await using var host = await StudioHost.StartAsync("Production", requirePolicy: true);

        var codes = await CallEverything(host, role);

        // The page itself loads before sign-in so the sign-in form can show; the API behind it is what the policy guards.
        Assert.Equal(HttpStatusCode.OK, codes[0]);
        Assert.All(codes.Skip(1), code => Assert.Equal(expected, code));
    }
}
