using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ClosedXML.Excel;
using static AspNet.Core.ReportForge.Excel.Tests.Xlsx;

namespace AspNet.Core.ReportForge.Excel.Tests;

/// <summary>Uploading a template in the studio: replacing an Excel report or adding one.</summary>
public sealed class UploadTests : IAsyncLifetime
{
    private StudioHost _host = null!;
    public async Task InitializeAsync() => _host = await StudioHost.StartAsync(editing: true);
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private const string Report = "Sales/Order.xlsx";

    private static byte[] Template(string title)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Sheet");
        ws.Cell("A1").Value = title + " {{Customer}}";
        ws.Cell("A2").Value = "{{#Items}}";
        ws.Cell("A3").Value = "{{Items.Name}}";
        ws.Cell("A4").Value = "{{/Items}}";
        return Save(wb);
    }

    private static string HashOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private string DiskPath(string relative) => Path.Combine(_host.Root, relative);

    // The raw file as the body, as the studio page sends it.
    private static HttpRequestMessage UploadRequest(string path, byte[]? body, string? version, bool header = true, HttpContent? content = null)
    {
        var url = "api/excel/upload?path=" + Uri.EscapeDataString(path) + (version is null ? "" : "&version=" + Uri.EscapeDataString(version));
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content ?? new ByteArrayContent(body!) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        if (header) request.Headers.Add("X-ReportForge", "1");
        return request;
    }

    [Theory]
    [InlineData("_Layouts/Hidden.xlsx")]
    [InlineData("Sales/_Draft.xlsx")]
    [InlineData("Sales/~$Lock.xlsx")]
    public async Task A_place_that_is_never_a_report_is_refused(string path)
    {
        var response = await Upload(path, Template("x"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.False(File.Exists(Path.Combine(_host.Root, path)));
    }

    private Task<HttpResponseMessage> Upload(string path, byte[] body, string? version = null, bool header = true, StudioHost? host = null) =>
        (host ?? _host).Client.SendAsync(UploadRequest(path, body, version, header));

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private string[] Tmp() => Directory.Exists(_host.Root)
        ? Directory.GetFiles(_host.Root, "*.tmp", SearchOption.AllDirectories) : [];

    private string[] Everything() => Directory.GetFileSystemEntries(_host.Root, "*", SearchOption.AllDirectories);

    private async Task<JsonElement> Preview(string path, string json = """{"customer":"ACME","items":[{"name":"a"}]}""")
    {
        var response = await _host.PostAsync("api/render", new { report = path, json, format = "html" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Json(response);
    }

    // ---- replace -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_replacement_is_saved_and_the_preview_shows_the_new_template_and_version()
    {
        var original = Template("Old");
        _host.Write(Report, original);
        var before = await Preview(Report);
        Assert.Equal(HashOf(original), before.GetProperty("version").GetString());
        var replacement = Template("Replaced");

        var response = await Upload(Report, replacement, before.GetProperty("version").GetString());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = await Json(response);
        Assert.Equal(Report, answer.GetProperty("path").GetString());
        Assert.Equal("excel", answer.GetProperty("format").GetString());
        Assert.Equal(HashOf(replacement), answer.GetProperty("version").GetString());
        Assert.Equal(2, answer.GetProperty("placeholders").GetInt32());
        Assert.Equal(1, answer.GetProperty("regions").GetInt32());
        Assert.Equal(replacement, await File.ReadAllBytesAsync(DiskPath(Report)));
        Assert.Empty(Tmp());

        var after = await Preview(Report);
        Assert.Equal(HashOf(replacement), after.GetProperty("version").GetString());
        Assert.Contains("Replaced ACME", after.GetProperty("sheets")[0].GetProperty("html").GetString());
        Assert.DoesNotContain("Old ACME", after.GetProperty("sheets")[0].GetProperty("html").GetString());
    }

    [Fact]
    public async Task A_real_render_uses_the_replaced_template()
    {
        _host.Write(Report, Template("Old"));
        var model = new Dictionary<string, object?> { ["Customer"] = "ACME", ["Items"] = new[] { new { Name = "a" } } };
        using (var first = Templates.Open(await _host.Engine.RenderExcelAsync(Report, model)))
            Assert.Equal("Old ACME", first.Worksheet(1).Cell("A1").GetString());           // now the store holds it

        var response = await Upload(Report, Template("Brand new"), HashOf(await File.ReadAllBytesAsync(DiskPath(Report))));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // The file was written a moment ago, so the store may re-read it a while: it must never answer with the old one.
        string? title = null;
        for (var attempt = 0; attempt < 30 && title != "Brand new ACME"; attempt++)
        {
            using var wb = Templates.Open(await _host.Engine.RenderExcelAsync(Report, model));
            title = wb.Worksheet(1).Cell("A1").GetString();
            if (title != "Brand new ACME") await Task.Delay(100);
        }
        Assert.Equal("Brand new ACME", title);
    }

    [Fact]
    public async Task A_stale_version_is_a_conflict_and_the_file_is_not_touched()
    {
        var original = Template("Old");
        _host.Write(Report, original);

        var response = await Upload(Report, Template("New"), HashOf([1, 2, 3]));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(HashOf(original), (await Json(response)).GetProperty("version").GetString());   // what is on disk now
        Assert.Equal(original, await File.ReadAllBytesAsync(DiskPath(Report)));
        Assert.Empty(Tmp());
    }

    [Fact]
    public async Task A_replacement_after_the_file_changed_on_disk_is_a_conflict()
    {
        var seen = Template("Seen");
        _host.Write(Report, seen);
        var version = (await Preview(Report)).GetProperty("version").GetString();
        var changed = _host.Write(Report, Template("Changed by someone"));
        var onDisk = await File.ReadAllBytesAsync(changed);

        var response = await Upload(Report, Template("Mine"), version);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(onDisk, await File.ReadAllBytesAsync(DiskPath(Report)));
    }

    [Theory]
    [InlineData("Missing/Report.xlsx")]
    [InlineData("Sales/Page.cshtml")]
    public async Task Replacing_something_that_is_not_an_Excel_report_is_not_found(string path)
    {
        _host.WriteText("Sales/Page.cshtml", "<p>page</p>");

        var response = await Upload(path, Template("X"), HashOf([1]));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("<p>page</p>", File.ReadAllText(DiskPath("Sales/Page.cshtml")));
        Assert.False(File.Exists(DiskPath("Missing/Report.xlsx")));
    }

    // ---- new ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_new_workbook_is_created_with_its_folders_and_is_listed_as_an_Excel_report()
    {
        var bytes = Template("Fresh");

        var response = await Upload("Brand/New/Folder/Fresh.xlsx", bytes);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = await Json(response);
        Assert.Equal("Brand/New/Folder/Fresh.xlsx", answer.GetProperty("path").GetString());
        Assert.Equal(HashOf(bytes), answer.GetProperty("version").GetString());
        Assert.Equal(bytes, await File.ReadAllBytesAsync(DiskPath("Brand/New/Folder/Fresh.xlsx")));

        JsonElement listed = default;
        for (var attempt = 0; attempt < 30 && listed.ValueKind == JsonValueKind.Undefined; attempt++)
        {
            var reports = await _host.Client.GetFromJsonAsync<JsonElement>("api/reports");
            foreach (var r in reports.EnumerateArray())
                if (r.GetProperty("relativePath").GetString() == "Brand/New/Folder/Fresh.xlsx") listed = r;
            if (listed.ValueKind == JsonValueKind.Undefined) await Task.Delay(100);
        }
        Assert.Equal("excel", listed.GetProperty("format").GetString());
        Assert.Contains("Fresh ACME", (await Preview("Brand/New/Folder/Fresh.xlsx")).GetProperty("sheets")[0].GetProperty("html").GetString());
    }

    [Fact]
    public async Task A_new_workbook_over_an_existing_path_is_a_conflict()
    {
        var original = Template("Old");
        _host.Write(Report, original);

        var response = await Upload(Report, Template("New"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(original, await File.ReadAllBytesAsync(DiskPath(Report)));
    }

    [Fact]
    public async Task A_new_workbook_over_another_kind_of_file_is_refused_and_that_file_stays()
    {
        _host.WriteText("Sales/Page.xlsx.json", "{}");
        _host.WriteText("Sales/Page.cshtml", "<p>x</p>");

        var response = await Upload("Sales/Page.cshtml", Template("X"));

        Assert.False(response.IsSuccessStatusCode);
        Assert.Equal("<p>x</p>", File.ReadAllText(DiskPath("Sales/Page.cshtml")));
    }

    // ---- refused content ---------------------------------------------------------------------------------------------

    public static TheoryData<string> BadFiles => new() { "not-a-zip", "empty", "macro", "bomb", "external-link", "bad-placeholder", "zip-without-workbook" };

    private static byte[] Bad(string kind) => kind switch
    {
        "not-a-zip" => "this is plain text, not a workbook"u8.ToArray(),
        "empty" => [],
        "macro" => Edit(Clean(), z => { Put(z, "xl/vbaProject.bin", new byte[] { 1, 2, 3 }); OverrideType(z, "/xl/vbaProject.bin", "application/vnd.ms-office.vbaProject"); }),
        "bomb" => Edit(Clean(), z => Put(z, "xl/theme/bomb.xml", Bloat(30_000_000))),
        "external-link" => Edit(Clean(), z =>
        {
            Put(z, "xl/externalLinks/externalLink1.xml", "<externalLink/>");
            OverrideType(z, "/xl/externalLinks/externalLink1.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.externalLink+xml");
            AddRelationship(z, "xl/_rels/workbook.xml.rels", RelBase + "externalLink", "externalLinks/externalLink1.xml");
        }),
        "bad-placeholder" => Templates.Sheet(ws => ws.Cell("A1").Value = "{{bad name}} and {{#Unclosed}}"),
        _ => Zip(("hello.txt", "hi")),
    };

    [Theory]
    [MemberData(nameof(BadFiles))]
    public async Task A_new_workbook_that_is_not_acceptable_is_refused_and_nothing_is_written(string kind)
    {
        var response = await Upload("Sales/Bad.xlsx", Bad(kind));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.False(string.IsNullOrWhiteSpace(JsonDocument.Parse(text).RootElement.GetProperty("message").GetString()));
        Assert.Empty(Everything());                                      // not even the folder
    }

    [Theory]
    [MemberData(nameof(BadFiles))]
    public async Task A_replacement_that_is_not_acceptable_is_refused_and_the_old_file_stays(string kind)
    {
        var original = Template("Old");
        _host.Write(Report, original);

        var response = await Upload(Report, Bad(kind), HashOf(original));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(original, await File.ReadAllBytesAsync(DiskPath(Report)));
        Assert.Empty(Tmp());
    }

    [Fact]
    public async Task Refusals_name_the_problem_so_that_it_can_be_fixed()
    {
        var notZip = await (await Upload("A.xlsx", Bad("not-a-zip"))).Content.ReadAsStringAsync();
        var macro = await (await Upload("B.xlsx", Bad("macro"))).Content.ReadAsStringAsync();
        var external = await (await Upload("C.xlsx", Bad("external-link"))).Content.ReadAsStringAsync();
        var placeholder = await Json(await Upload("D.xlsx", Bad("bad-placeholder")));

        Assert.Contains("not", notZip, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("zip", notZip, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Macros are not allowed", macro);
        Assert.Contains("external", external, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("template", placeholder.GetProperty("type").GetString());
        var diagnostics = placeholder.GetProperty("diagnostics").EnumerateArray().Select(d => d.GetProperty("message").GetString()!).ToList();
        Assert.Contains(diagnostics, d => d.Contains("S!A1"));           // the cell is named
    }

    [Fact]
    public async Task A_macro_workbook_name_is_refused_whatever_it_holds()
    {
        var response = await Upload("Sales/Macro.xlsm", Template("X"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Empty(Everything());
    }

    // ---- size --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_body_over_the_template_limit_is_refused_with_413_and_nothing_is_written()
    {
        await using var small = await StudioHost.StartAsync(o => { o.MaxTemplateBytes = 20_000; o.MaxTemplateUncompressedBytes = 400_000; }, editing: true);
        var big = Oversized();
        Assert.True(big.Length > 20_000);

        var response = await Upload("Big.xlsx", big, host: small);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("limit", (await Json(response)).GetProperty("type").GetString());
        Assert.Empty(Directory.GetFileSystemEntries(small.Root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_body_over_the_limit_without_a_content_length_is_counted_as_it_arrives()
    {
        await using var small = await StudioHost.StartAsync(o => { o.MaxTemplateBytes = 20_000; o.MaxTemplateUncompressedBytes = 400_000; }, editing: true);
        var big = Oversized();

        var response = await small.Client.SendAsync(UploadRequest("Big.xlsx", null, null, content: new Chunked(big)));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(Directory.GetFileSystemEntries(small.Root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_body_without_a_content_length_that_fits_is_accepted()
    {
        var bytes = Template("Chunked");

        var response = await _host.Client.SendAsync(UploadRequest("Chunked.xlsx", null, null, content: new Chunked(bytes)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(DiskPath("Chunked.xlsx")));
    }

    [Fact]
    public async Task A_body_at_the_limit_is_not_refused_for_its_size()
    {
        var bytes = Template("Exact");
        await using var exact = await StudioHost.StartAsync(o => o.MaxTemplateBytes = bytes.Length, editing: true);

        var response = await Upload("Exact.xlsx", bytes, host: exact);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // A workbook with a part of random bytes, which do not pack: well over the 20,000 bytes allowed in these tests.
    private static byte[] Oversized() => Edit(Clean(), z => Put(z, "xl/media/random.bin", RandomNumberGenerator.GetBytes(40_000)));

    private sealed class Chunked(byte[] bytes) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
        {
            // In pieces, and with no length stated up front.
            for (var offset = 0; offset < bytes.Length; offset += 4096)
            {
                await stream.WriteAsync(bytes.AsMemory(offset, Math.Min(4096, bytes.Length - offset)));
                await stream.FlushAsync();
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    // ---- access ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Without_editing_the_endpoint_answers_403_and_writes_nothing()
    {
        await using var readOnly = await StudioHost.StartAsync();

        var response = await Upload("New.xlsx", Template("X"), host: readOnly);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(Directory.GetFileSystemEntries(readOnly.Root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Editing_is_off_outside_development_even_when_it_is_switched_on()
    {
        await using var production = await StudioHost.StartAsync(editing: true, environment: "Production");

        var response = await Upload("New.xlsx", Template("X"), host: production);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(Directory.GetFileSystemEntries(production.Root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Without_the_studio_header_the_upload_is_refused()
    {
        var original = Template("Old");
        _host.Write(Report, original);

        var replace = await Upload(Report, Template("New"), HashOf(original), header: false);
        var add = await Upload("Other.xlsx", Template("New"), header: false);

        Assert.Equal(HttpStatusCode.Forbidden, replace.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, add.StatusCode);
        Assert.Equal(original, await File.ReadAllBytesAsync(DiskPath(Report)));
        Assert.False(File.Exists(DiskPath("Other.xlsx")));
    }

    [Fact]
    public async Task A_cross_site_upload_is_refused()
    {
        var request = UploadRequest("Evil.xlsx", Template("X"), null);
        request.Headers.Add("Sec-Fetch-Site", "cross-site");

        var response = await _host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(File.Exists(DiskPath("Evil.xlsx")));
    }

    [Fact]
    public async Task The_studios_policy_applies_to_uploads()
    {
        await using var guarded = await StudioHost.StartAsync(editing: true, requirePolicy: true);
        var request = UploadRequest("New.xlsx", Template("X"), null);

        var anonymous = await guarded.Client.SendAsync(request);
        var admin = UploadRequest("New.xlsx", Template("X"), null);
        admin.Headers.Add("X-Role", "admin");
        var allowed = await guarded.Client.SendAsync(admin);

        Assert.NotEqual(HttpStatusCode.OK, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.True(File.Exists(Path.Combine(guarded.Root, "New.xlsx")));
    }

    // ---- paths -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("../Out.xlsx")]
    [InlineData("Sales/../../Out.xlsx")]
    [InlineData("..%2F..%2FOut.xlsx")]
    [InlineData("/tmp/Out.xlsx")]
    [InlineData("C:/Out.xlsx")]
    [InlineData(".hidden.xlsx")]
    [InlineData("Sales/.git/Out.xlsx")]
    [InlineData("Sales/CON.xlsx")]
    [InlineData("")]
    public async Task Paths_that_leave_the_reports_or_are_not_allowed_are_refused(string path)
    {
        var response = await Upload(path, Template("X"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Empty(Everything());
        Assert.False(File.Exists(Path.Combine(_host.Root, "..", "Out.xlsx")));
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "Out.xlsx")));
    }

    [Theory]
    [InlineData("Sales/Page.cshtml")]
    [InlineData("Sales/Data.json")]
    [InlineData("Sales/Order.xlsx.meta.json")]
    public async Task Only_a_workbook_path_is_accepted(string path)
    {
        var response = await Upload(path, Template("X"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Empty(Everything());
    }

    [Fact]
    public async Task A_link_is_refused_as_a_target_and_as_a_folder()
    {
        if (OperatingSystem.IsWindows()) return; // links need a privilege there
        var outside = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(_host.Root)!, "Outside"));
        var target = Path.Combine(outside.FullName, "Target.xlsx");
        var original = Template("Outside");
        await File.WriteAllBytesAsync(target, original);
        File.CreateSymbolicLink(DiskPath("Link.xlsx"), target);
        Directory.CreateSymbolicLink(DiskPath("Alias"), outside.FullName);

        var onFile = await Upload("Link.xlsx", Template("X"), HashOf(original));
        var asNew = await Upload("Link.xlsx", Template("X"));
        var inFolder = await Upload("Alias/New.xlsx", Template("X"));

        Assert.NotEqual(HttpStatusCode.OK, onFile.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, asNew.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, inFolder.StatusCode);
        Assert.Equal(original, await File.ReadAllBytesAsync(target));
        Assert.False(File.Exists(Path.Combine(outside.FullName, "New.xlsx")));
    }

    [Fact]
    public async Task A_workbook_cannot_be_written_through_the_text_endpoint()
    {
        var original = Template("Old");
        var path = _host.Write(Report, original);

        var overwrite = await _host.PostAsync("api/file", new { path = Report, content = "text", version = HashOf(original) });
        var create = await _host.PostAsync("api/file/new", new { path = "Sales/Created.xlsx" });

        Assert.False(overwrite.IsSuccessStatusCode);
        Assert.False(create.IsSuccessStatusCode);
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
        Assert.False(File.Exists(DiskPath("Sales/Created.xlsx")));
    }

    [Fact]
    public async Task The_upload_is_not_a_way_to_write_a_text_template()
    {
        var response = await Upload("Sales/Evil.cshtml", "@{ System.IO.File.Delete(\"x\"); }"u8.ToArray());

        Assert.False(response.IsSuccessStatusCode);
        Assert.Empty(Everything());
    }
}
