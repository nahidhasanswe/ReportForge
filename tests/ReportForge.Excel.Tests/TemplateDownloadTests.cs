using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ClosedXML.Excel;
using static AspNet.Core.ReportForge.Excel.Tests.Xlsx;

namespace AspNet.Core.ReportForge.Excel.Tests;

/// <summary>The studio hands back the template file itself, and can replace one that no longer opens.</summary>
public sealed class TemplateDownloadTests : IAsyncLifetime
{
    private StudioHost _host = null!;
    public async Task InitializeAsync() => _host = await StudioHost.StartAsync(editing: true);
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private static byte[] Template()
    {
        using var wb = new XLWorkbook();
        wb.AddWorksheet("S").Cell("A1").Value = "{{Name}}";
        return Save(wb);
    }

    private static string HashOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    [Fact]
    public async Task The_template_download_is_the_file_on_disk_not_a_render()
    {
        var bytes = Template();
        _host.Write("Sales/Order.xlsx", bytes);

        var response = await _host.Client.GetAsync("api/excel/template?report=" + Uri.EscapeDataString("Sales/Order.xlsx"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ReportFormats.ExcelContentType, response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());
        Assert.Contains("Order.xlsx", response.Content.Headers.ContentDisposition!.ToString());
    }

    [Theory]
    [InlineData("Missing/None.xlsx", HttpStatusCode.NotFound)]
    [InlineData("../secret.xlsx", HttpStatusCode.NotFound)]
    [InlineData("Sales/Page.cshtml", HttpStatusCode.NotFound)]
    public async Task The_download_serves_only_listed_Excel_reports(string report, HttpStatusCode expected)
    {
        _host.Write("Sales/Order.xlsx", Template());
        _host.Write("Sales/Page.cshtml", "<p>x</p>"u8.ToArray());
        var response = await _host.Client.GetAsync("api/excel/template?report=" + Uri.EscapeDataString(report));
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task The_download_needs_template_editing()
    {
        await using var closed = await StudioHost.StartAsync(editing: false);
        closed.Write("Sales/Order.xlsx", Template());
        var response = await closed.Client.GetAsync("api/excel/template?report=" + Uri.EscapeDataString("Sales/Order.xlsx"));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_template_that_fails_to_preview_says_which_version_is_on_disk_so_it_can_be_replaced()
    {
        // A macro-enabled package: refused when the template is read.
        var bad = Edit(Template(), z => { Put(z, "xl/vbaProject.bin", new byte[] { 1, 2, 3 }); OverrideType(z, "/xl/vbaProject.bin", "application/vnd.ms-office.vbaProject"); });
        _host.Write("Sales/Broken.xlsx", bad);

        var preview = await _host.PostAsync("api/render", new { report = "Sales/Broken.xlsx", json = "{}", format = "html" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, preview.StatusCode);
        var error = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("template", error.GetProperty("type").GetString());
        var version = error.GetProperty("version").GetString();
        Assert.Equal(HashOf(bad), version);

        // And with that version it can be replaced by a good one.
        var good = Template();
        var upload = new HttpRequestMessage(HttpMethod.Post, "api/excel/upload?path=Sales%2FBroken.xlsx&version=" + version)
        { Content = new ByteArrayContent(good) };
        upload.Headers.Add("X-ReportForge", "1");
        var response = await _host.Client.SendAsync(upload);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(good, await File.ReadAllBytesAsync(Path.Combine(_host.Root, "Sales/Broken.xlsx")));
    }
}

/// <summary>Files that are another spreadsheet format under an .xlsx name are named as such.</summary>
public sealed class WrongFormatHintTests
{
    private static ReportTemplateException Refused(byte[] bytes) =>
        Assert.Throws<ReportTemplateException>(() => new TemplatePackageInspector(ExcelLimits.From(new ExcelReportOptions())).Inspect(bytes));

    [Fact]
    public void An_Apple_Numbers_file_is_named_and_the_export_is_suggested()
    {
        var numbers = Zip(("Index/Document.iwa", "x"), ("Data/a.png", "y"));
        Assert.Contains("Apple Numbers", Refused(numbers).Message);
        Assert.Contains("Export To > Excel", Refused(numbers).Message);
    }

    [Fact]
    public void An_OpenDocument_spreadsheet_is_named()
    {
        var ods = Zip(("mimetype", "application/vnd.oasis.opendocument.spreadsheet"), ("content.xml", "<x/>"));
        Assert.Contains(".ods", Refused(ods).Message);
    }

    [Fact]
    public void An_old_xls_file_is_named()
    {
        byte[] xls = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0, 0, 0];
        Assert.Contains(".xls", Refused(xls).Message);
    }

    [Fact]
    public void Another_zip_without_a_content_types_part_keeps_the_general_message()
    {
        Assert.Contains("[Content_Types].xml", Refused(Zip(("readme.txt", "hi"))).Message);
    }

    [Fact]
    public async Task The_studio_problem_line_has_no_empty_location_prefix()
    {
        await using var host = await StudioHost.StartAsync(editing: true);
        var request = new HttpRequestMessage(HttpMethod.Post, "api/excel/upload?path=Sales%2FNew.xlsx")
        { Content = new ByteArrayContent(Zip(("Index/Document.iwa", "x"))) };
        request.Headers.Add("X-ReportForge", "1");
        var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var message = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("diagnostics")[0].GetProperty("message").GetString()!;
        Assert.StartsWith("This is an Apple Numbers file", message);
    }
}
