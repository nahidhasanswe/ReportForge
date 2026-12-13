using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;

namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class StudioTests : IAsyncLifetime
{
    private StudioHost _host = null!;
    public async Task InitializeAsync() => _host = await StudioHost.StartAsync();
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private const string Report = "Sales/Order.xlsx";

    // A template as a designer would make it: a header, a date, a table, a total, and a sheet that is hidden.
    private static byte[] OrderTemplate()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Order");
        ws.Cell("A1").Value = "Order {{Number}}";
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("B1").Value = "{{Date}}"; ws.Cell("B1").Style.DateFormat.Format = "yyyy-mm-dd";
        ws.Cell("A3").Value = "{{#Items}}";
        ws.Cell("A4").Value = "{{Items.Name}}"; ws.Cell("B4").Value = "{{Items.Qty}}"; ws.Cell("C4").Value = "{{Items.Price}}";
        ws.Cell("C4").Style.NumberFormat.Format = "#,##0.00";
        ws.Cell("A5").Value = "{{/Items}}";
        ws.Cell("A6").Value = "Total"; ws.Cell("B6").FormulaA1 = "SUM(B4:B4)";
        ws.Range("A8:B8").Merge().Value = "Thank you";
        wb.AddWorksheet("Notes").Cell("A1").Value = "internal";
        wb.Worksheet("Notes").Visibility = XLWorksheetVisibility.Hidden;
        return Xlsx.Save(wb);
    }

    private static string Sample(int items = 3, string? extra = null) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["number"] = "A-17", ["date"] = "2026-12-13",
        ["items"] = Enumerable.Range(1, items).Select(i => new { name = "Item " + i, qty = i, price = i * 1.5 }).ToArray(),
        ["extra"] = extra,
    }.Where(p => p.Key != "extra" || extra is not null).ToDictionary(p => p.Key, p => p.Value));

    private async Task<JsonElement> Preview(string json, string? report = null)
    {
        var response = await _host.PostAsync("api/render", new { report = report ?? Report, json, format = "html" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    // ---- preview -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_catalog_lists_the_workbook_as_Excel_and_the_preview_has_the_agreed_shape()
    {
        _host.Write(Report, OrderTemplate());

        var reports = await _host.Client.GetFromJsonAsync<JsonElement>("api/reports");
        var payload = await Preview(Sample());

        Assert.Equal("excel", reports[0].GetProperty("format").GetString());
        Assert.Equal("excel", payload.GetProperty("format").GetString());
        var sheets = payload.GetProperty("sheets").EnumerateArray().ToList();
        Assert.Equal(new[] { "Order", "Notes" }, sheets.Select(s => s.GetProperty("name").GetString()!).ToArray());
        Assert.Equal(8, sheets[0].GetProperty("rows").GetInt32());                         // 3 items replace the 3 rows of the markers and the item row, so the 8 rows stay 8
        Assert.False(sheets[0].GetProperty("truncated").GetBoolean());
        Assert.Contains("Order A-17", sheets[0].GetProperty("html").GetString());
        Assert.Contains("2026-12-13", sheets[0].GetProperty("html").GetString());
        Assert.Contains("Item 3", sheets[0].GetProperty("html").GetString());
        Assert.Contains("colspan=\"2\"", sheets[0].GetProperty("html").GetString());          // the merged "Thank you"
        Assert.True(sheets[1].GetProperty("hidden").GetBoolean());
        Assert.Equal("", sheets[1].GetProperty("html").GetString());                         // hidden sheets are listed, not shown
        Assert.False(string.IsNullOrEmpty(payload.GetProperty("css").GetString()));
        Assert.True(payload.GetProperty("stats").GetProperty("ms").GetInt64() >= 0);
    }

    [Fact]
    public async Task The_contract_panel_lists_placeholders_regions_and_unused_members()
    {
        _host.Write(Report, OrderTemplate());

        var payload = await Preview(Sample(items: 2, extra: "x"));
        var contract = payload.GetProperty("contract");

        var placeholders = contract.GetProperty("placeholders").EnumerateArray().ToList();
        Assert.Contains(placeholders, p => p.GetProperty("path").GetString() == "Number" && p.GetProperty("cell").GetString() == "Order!A1" && p.GetProperty("resolved").GetBoolean());
        Assert.Contains(placeholders, p => p.GetProperty("path").GetString() == "Items.Qty" && p.GetProperty("kind").GetString() == "field" && p.GetProperty("region").GetString() == "Items");
        Assert.Equal(new[] { "extra" }, contract.GetProperty("unusedJsonMembers").EnumerateArray().Select(m => m.GetString()!).ToArray());
        var region = Assert.Single(contract.GetProperty("regions").EnumerateArray());
        Assert.Equal(("Items", "Order", "4:4", 2), (region.GetProperty("name").GetString(), region.GetProperty("sheet").GetString(), region.GetProperty("rows").GetString(), region.GetProperty("items").GetInt32()));
    }

    [Fact]
    public async Task Missing_values_still_preview_and_are_listed_as_problems_with_their_cell()
    {
        _host.Write(Report, OrderTemplate());

        var payload = await Preview("""{"number":"A-1","items":[{"name":"a","qty":1}]}""");

        var problems = payload.GetProperty("problems").EnumerateArray().ToList();
        Assert.Contains(problems, p => p.GetProperty("code").GetString() == "unresolved-placeholder" && p.GetProperty("cell").GetString() == "Order!B1");
        Assert.Contains(problems, p => p.GetProperty("cell").GetString() == "Order!C4");
        Assert.DoesNotContain("A-1", string.Concat(problems.Select(p => p.GetProperty("message").GetString())));
        var unresolved = payload.GetProperty("contract").GetProperty("placeholders").EnumerateArray().Where(p => !p.GetProperty("resolved").GetBoolean()).Select(p => p.GetProperty("path").GetString());
        Assert.Contains("Date", unresolved);
    }

    [Fact]
    public async Task A_list_with_no_items_is_a_warning()
    {
        _host.Write(Report, OrderTemplate());

        var payload = await Preview("""{"number":"A","date":"2026-01-01","items":[]}""");

        Assert.Contains(payload.GetProperty("problems").EnumerateArray(), p => p.GetProperty("severity").GetString() == "warning" && p.GetProperty("code").GetString() == "empty-region");
    }

    [Fact]
    public async Task Formulas_show_a_marker_with_the_expression_on_hover()
    {
        _host.Write(Report, OrderTemplate());

        var html = (await Preview(Sample())).GetProperty("sheets")[0].GetProperty("html").GetString()!;

        Assert.Contains("(formula)", html);
        Assert.Contains("title=\"=SUM(B3:B5)\"", html);
    }

    [Fact]
    public async Task Text_from_the_data_is_always_encoded_text()
    {
        _host.Write(Report, OrderTemplate());
        var corpus = new[]
        {
            "<script>alert(1)</script>", "\"><img src=x onerror=alert(1)>", "<iframe src=javascript:alert(1)>", "javascript:alert(1)",
            "http://attacker.example/x", "<a href=\"http://x\">x</a>", "</td></tr></table><script>1</script>", "&lt;b&gt; & <b>",
            "=HYPERLINK(\"http://x\",\"y\")", "<style>*{display:none}</style>", "‮evil",
        };
        var json = JsonSerializer.Serialize(new { number = corpus[0], date = "2026-01-01", items = corpus.Select((c, i) => new { name = c, qty = i, price = 1 }) });

        var payload = await Preview(json);
        var html = string.Concat(payload.GetProperty("sheets").EnumerateArray().Select(s => s.GetProperty("html").GetString()));

        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<iframe", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<a ", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<style", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<b>", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
        Assert.Contains("http://attacker.example/x", html);            // shown as text
        // The only markup is the table's own, so each tag name found is one of ours.
        var tags = System.Text.RegularExpressions.Regex.Matches(html, @"<(/?)([a-zA-Z0-9]+)").Select(m => m.Groups[2].Value.ToLowerInvariant()).Distinct();
        Assert.Subset(new HashSet<string> { "table", "colgroup", "col", "tbody", "tr", "td" }, tags.ToHashSet());
    }

    [Fact]
    public async Task The_style_sheet_has_only_properties_the_preview_writes()
    {
        var template = Templates.Sheet(ws =>
        {
            ws.Cell("A1").Value = "{{Name}}";
            ws.Cell("A1").Style.Font.Bold = true; ws.Cell("A1").Style.Font.FontColor = XLColor.Red;
            ws.Cell("A1").Style.Fill.BackgroundColor = XLColor.LightBlue; ws.Cell("A1").Style.Border.BottomBorder = XLBorderStyleValues.Medium;
            ws.Cell("A1").Style.Font.FontName = "x;}</style><script>alert(1)</script>{";       // not copied anywhere
        });
        _host.Write("S.xlsx", template);

        var css = (await Preview("""{"name":"n"}""", "S.xlsx")).GetProperty("css").GetString()!;

        Assert.DoesNotContain("script", css);
        Assert.DoesNotContain("<", css);
        Assert.Contains("font-weight:700", css);
        Assert.Contains("color:#ff0000", css);
        Assert.Contains("border-bottom:2px solid #000", css);
    }

    [Fact]
    public async Task A_long_list_is_cut_for_the_preview_but_limits_apply_to_the_whole_sample()
    {
        await using var small = await StudioHost.StartAsync(o => { o.StudioPreviewItems = 10; o.StudioPreviewRows = 5; o.MaxRows = 1_000; });
        small.Write(Report, OrderTemplate());
        string Big(int n) => Sample(n);

        var response = await small.PostAsync("api/render", new { report = Report, json = Big(500), format = "html" });
        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        var sheet = payload.GetProperty("sheets")[0];

        Assert.Equal(5, sheet.GetProperty("shownRows").GetInt32());
        Assert.True(sheet.GetProperty("truncated").GetBoolean());
        Assert.Equal(500 + 5, sheet.GetProperty("rows").GetInt32());                           // the real size of the result, not of the preview
        Assert.Equal(500, payload.GetProperty("contract").GetProperty("regions")[0].GetProperty("items").GetInt32());

        var tooMany = await small.PostAsync("api/render", new { report = Report, json = Big(1_500), format = "html" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooMany.StatusCode);
        Assert.Equal("limit", (await tooMany.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
    }

    [Fact]
    public async Task A_preview_over_its_size_cap_is_an_error_that_says_so()
    {
        await using var small = await StudioHost.StartAsync(o => { o.StudioPreviewMaxBytes = 64 * 1024; o.StudioPreviewRows = 5_000; o.StudioPreviewItems = 5_000; });
        small.Write(Report, OrderTemplate());
        var json = Sample(3_000);

        var response = await small.PostAsync("api/render", new { report = Report, json, format = "html" });
        var error = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("limit", error.GetProperty("type").GetString());
        Assert.Contains("StudioPreviewMaxBytes", error.GetProperty("message").GetString());
    }

    [Fact]
    public async Task A_template_with_mistakes_lists_each_with_its_cell()
    {
        _host.Write("Bad.xlsx", Templates.Sheet(ws => { ws.Cell("A1").Value = "{{bad name}}"; ws.Cell("B2").Value = "{{x"; }));

        var response = await _host.PostAsync("api/render", new { report = "Bad.xlsx", json = "{}", format = "html" });
        var error = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("template", error.GetProperty("type").GetString());
        var messages = error.GetProperty("diagnostics").EnumerateArray().Select(d => d.GetProperty("message").GetString()).ToList();
        Assert.Contains(messages, m => m!.StartsWith("S!A1:"));
        Assert.Contains(messages, m => m!.StartsWith("S!B2:"));
    }

    [Fact]
    public async Task Bad_JSON_is_a_model_error_and_an_unknown_report_is_not_found()
    {
        _host.Write(Report, OrderTemplate());

        var bad = await _host.PostAsync("api/render", new { report = Report, json = "{ nope", format = "html" });
        var missing = await _host.PostAsync("api/render", new { report = "Nothing.xlsx", json = "{}", format = "html" });

        Assert.Equal("model", (await bad.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task A_second_preview_of_the_same_report_replaces_the_first()
    {
        await using var one = await StudioHost.StartAsync(o => { o.MaxConcurrentRenders = 1; o.QueueWaitTimeout = TimeSpan.FromSeconds(30); });
        one.Write(Report, OrderTemplate());
        // Hold the only slot with a render that is stuck, so that previews have to wait for it.
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        IEnumerable<Line> Stuck() { started.Set(); release.Wait(); yield return new Line("a", 1, 1m); }
        var holder = one.Engine.RenderExcelAsync(Report, new Dictionary<string, object?> { ["Number"] = "x", ["Date"] = DateTime.Now, ["Items"] = Stuck() });
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));

        var first = one.PostAsync("api/render", new { report = Report, json = Sample(), format = "html" });
        await Task.Delay(500);
        var second = one.PostAsync("api/render", new { report = Report, json = Sample(), format = "html" });

        var superseded = await first;
        Assert.Equal(HttpStatusCode.Conflict, superseded.StatusCode);
        Assert.Equal("superseded", (await superseded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());

        release.Set();
        Assert.Equal(HttpStatusCode.OK, (await second).StatusCode);
        await holder;
    }

    // ---- download ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_download_has_the_attachment_headers_and_opens_with_the_sample_in_it()
    {
        _host.Write(Report, OrderTemplate());

        var response = await _host.PostAsync("api/excel/download", new { report = Report, json = Sample(items: 2), format = "x" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ReportFormats.ExcelContentType, response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("Order.xlsx", response.Content.Headers.ContentDisposition.FileNameStar ?? response.Content.Headers.ContentDisposition.FileName?.Trim('"'));
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        using var wb = Templates.Open(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("Order A-17", wb.Worksheet("Order").Cell("A1").GetString());
        Assert.Equal("Item 2", wb.Worksheet("Order").Cell("A4").GetString());
    }

    [Theory]
    [InlineData("Order", "Order")]
    [InlineData("a\"b\r\nc;d/e\\f", "a_b__c_d_e_f")]
    [InlineData("..", "report")]
    [InlineData("   ", "report")]
    [InlineData("Ünï", "Ünï")]
    public void File_names_for_headers_have_no_quotes_separators_or_control_characters(string name, string expected)
    {
        Assert.Equal(expected, ExcelStudioFormat.SafeFileName(name));
    }

    [Fact]
    public async Task The_download_uses_the_production_limits_and_not_the_cut_preview()
    {
        await using var small = await StudioHost.StartAsync(o => { o.StudioPreviewItems = 3; o.MaxRows = 1_000; });
        small.Write(Report, OrderTemplate());

        var response = await small.PostAsync("api/excel/download", new { report = Report, json = Sample(items: 50), format = "x" });

        using var wb = Templates.Open(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("Item 50", wb.Worksheet("Order").Cell("A52").GetString());      // items start at row 3: the marker row is gone
        Assert.Equal("Total", wb.Worksheet("Order").Cell("A53").GetString());
    }

    // ---- check -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_sample_that_fits_passes_the_strict_check()
    {
        _host.Write(Report, OrderTemplate());

        var response = await _host.PostAsync("api/excel/check", new { report = Report, json = Sample(), format = "x" });
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(result.GetProperty("ok").GetBoolean(), result.ToString());
        Assert.True(result.GetProperty("stats").GetProperty("outputBytes").GetInt64() > 0);
    }

    [Fact]
    public async Task The_strict_check_fails_on_unused_members_and_missing_values_and_names_them()
    {
        _host.Write(Report, OrderTemplate());

        var response = await _host.PostAsync("api/excel/check", new { report = Report, json = """{"number":"A","typo":1,"items":[{"name":"a","qty":1}]}""", format = "x" });
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.False(result.GetProperty("ok").GetBoolean());
        var findings = result.GetProperty("findings").EnumerateArray().ToList();
        Assert.Contains(findings, f => f.GetProperty("code").GetString() == "unused-json-member" && f.GetProperty("message").GetString()!.Contains("'typo'"));
        Assert.Contains(findings, f => f.GetProperty("code").GetString() == "unresolved-placeholder" && f.GetProperty("cell").GetString() == "Order!B1");
    }

    [Fact]
    public async Task The_strict_check_finds_formulas_that_give_errors()
    {
        _host.Write("F.xlsx", Templates.Sheet(ws => { ws.Cell("A1").Value = "{{N}}"; ws.Cell("B1").FormulaA1 = "A1/0"; }));

        var result = await (await _host.PostAsync("api/excel/check", new { report = "F.xlsx", json = """{"n":1}""", format = "x" })).Content.ReadFromJsonAsync<JsonElement>();

        Assert.False(result.GetProperty("ok").GetBoolean());
        Assert.Contains(result.GetProperty("findings").EnumerateArray(), f => f.GetProperty("code").GetString() == "formula-error" && f.GetProperty("cell").GetString() == "S!B1");
    }

    // ---- sample ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_sample_is_built_from_the_placeholders_with_values_that_suit_each_cells_format()
    {
        _host.Write(Report, OrderTemplate());

        var response = await _host.PostAsync("api/excel/sample", new { report = Report, json = (string?)null, format = "x" });
        var json = JsonDocument.Parse((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("json").GetString()!).RootElement;

        Assert.Equal("", json.GetProperty("Number").GetString());
        Assert.Equal("2024-01-01", json.GetProperty("Date").GetString());                       // a date format
        var item = Assert.Single(json.GetProperty("Items").EnumerateArray());
        Assert.Equal("", item.GetProperty("Name").GetString());
        Assert.Equal("", item.GetProperty("Qty").GetString());                                  // General: text
        Assert.Equal(0, item.GetProperty("Price").GetInt32());                                  // #,##0.00: a number
    }

    [Fact]
    public async Task An_existing_sample_is_completed_and_never_changed()
    {
        _host.Write(Report, OrderTemplate());
        var existing = """{"number":"KEEP","extra":{"a":1},"items":[{"name":"mine"},{"NAME":"also"}]}""";

        var response = await _host.PostAsync("api/excel/sample", new { report = Report, json = existing, format = "x" });
        var json = JsonDocument.Parse((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("json").GetString()!).RootElement;

        Assert.Equal("KEEP", json.GetProperty("number").GetString());
        Assert.False(json.TryGetProperty("Number", out _));                                     // matched without regard to case
        Assert.Equal(1, json.GetProperty("extra").GetProperty("a").GetInt32());
        Assert.Equal("2024-01-01", json.GetProperty("Date").GetString());
        var items = json.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.Equal("mine", items[0].GetProperty("name").GetString());
        Assert.True(items[0].TryGetProperty("Qty", out _));
        Assert.Equal("also", items[1].GetProperty("NAME").GetString());
    }

    [Fact]
    public async Task A_broken_existing_sample_is_refused_and_not_replaced()
    {
        _host.Write(Report, OrderTemplate());

        var response = await _host.PostAsync("api/excel/sample", new { report = Report, json = "{ broken", format = "x" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("model", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
    }

    [Theory]
    [InlineData("General", false, false)]
    [InlineData("@", false, false)]
    [InlineData("0.00", true, false)]
    [InlineData("#,##0", true, false)]
    [InlineData("$#,##0.00;[Red]($#,##0.00)", true, false)]
    [InlineData("0.00E+00", true, false)]
    [InlineData("yyyy-mm-dd", false, true)]
    [InlineData("dd/mm/yyyy hh:mm", false, true)]
    [InlineData("[$-409]mmmm d, yyyy", false, true)]
    [InlineData("\"day\" 0", true, false)]
    [InlineData("\"year\" @", false, false)]
    public void Number_formats_suggest_the_kind_of_sample_value(string format, bool number, bool date)
    {
        var hint = TemplateParser.HintOf(format);

        Assert.Equal(date ? SampleHint.Date : number ? SampleHint.Number : SampleHint.Text, hint);
    }

    // ---- what the studio does not do ---------------------------------------------------------------------------------

    [Fact]
    public async Task A_workbook_is_never_offered_to_the_text_editor_or_overwritten_by_it()
    {
        await using var editing = await StudioHost.StartAsync(editing: true);
        var path = editing.Write(Report, OrderTemplate());
        var before = await File.ReadAllBytesAsync(path);

        var listed = await editing.Client.GetStringAsync("api/files");
        var read = await editing.Client.GetAsync("api/file?path=" + Uri.EscapeDataString(Report));
        var write = await editing.PostAsync("api/file", new { path = Report, content = "overwritten", version = "x" });

        Assert.DoesNotContain(".xlsx", listed);
        Assert.NotEqual(HttpStatusCode.OK, read.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, write.StatusCode);
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
    }

    // ---- access ------------------------------------------------------------------------------------------------------

    public static TheoryData<string> Endpoints => new() { "api/render", "api/excel/download", "api/excel/check", "api/excel/sample" };

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task Every_endpoint_needs_the_studios_policy_when_it_has_one(string endpoint)
    {
        await using var guarded = await StudioHost.StartAsync(requirePolicy: true, environment: "Production");
        guarded.Write(Report, OrderTemplate());
        var body = new { report = Report, json = Sample(), format = "html" };

        var anonymous = await guarded.PostAsync(endpoint, body);
        var wrongRole = await guarded.PostAsync(endpoint, body, role: "viewer");
        var admin = await guarded.PostAsync(endpoint, body, role: "admin");

        Assert.Contains(anonymous.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Redirect, HttpStatusCode.Found });
        Assert.Equal(HttpStatusCode.Forbidden, wrongRole.StatusCode);
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
    }

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task Every_endpoint_rejects_requests_from_other_sites_and_ones_without_the_header(string endpoint)
    {
        _host.Write(Report, OrderTemplate());
        var body = new { report = Report, json = Sample(), format = "html" };

        var noHeader = await _host.PostAsync(endpoint, body, header: false);
        var otherOrigin = await _host.PostAsync(endpoint, body, origin: "http://evil.example");
        var otherSite = await _host.PostAsync(endpoint, body, site: "cross-site");

        Assert.Equal(HttpStatusCode.Forbidden, noHeader.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherOrigin.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherSite.StatusCode);
    }

    [Theory]
    [InlineData("api/excel/download")]
    [InlineData("api/excel/check")]
    [InlineData("api/excel/sample")]
    public async Task The_Excel_endpoints_do_not_work_for_a_report_that_is_not_a_workbook(string endpoint)
    {
        _host.Write("Page.cshtml", "<p>x</p>"u8.ToArray());

        var response = await _host.PostAsync(endpoint, new { report = "Page.cshtml", json = "{}", format = "x" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
