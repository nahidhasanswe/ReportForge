using System.IO.Compression;
using AspNet.Core.ReportForge.Testing;
using ClosedXML.Excel;

namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class VerifierTests
{
    private static byte[] Greeting() => Templates.Sheet(ws =>
    {
        ws.Cell("A1").Value = "Hello {{Name}}";
        ws.Cell("A2").Value = "{{Count}}";
    });

    private static async Task<ReportVerificationResult> Verify(ExcelHost host, Action<ReportVerifierOptions>? configure = null)
    {
        var options = new ReportVerifierOptions();
        configure?.Invoke(options);
        return await ReportVerifier.VerifyAsync(host.Services, options);
    }

    private static void Sample(ExcelHost host, string name, string json) =>
        File.WriteAllText(Path.Combine(host.Root, name + ".sample.json"), json);

    [Fact]
    public async Task A_report_whose_sample_fits_passes()
    {
        await using var host = new ExcelHost();
        host.Write("Greeting.xlsx", Greeting());
        Sample(host, "Greeting", """{"Name":"Ada","Count":3}""");

        var result = await Verify(host);

        result.EnsureSucceeded();
        Assert.Single(result.Reports);
    }

    [Fact]
    public async Task A_sample_missing_a_value_fails_and_names_the_cell()
    {
        await using var host = new ExcelHost();
        host.Write("Greeting.xlsx", Greeting());
        Sample(host, "Greeting", """{"Name":"Ada"}""");

        var result = await Verify(host);

        Assert.False(result.Succeeded);
        Assert.Contains("Count", result.ToString());
    }

    [Fact]
    public async Task A_sample_member_that_nothing_reads_fails()
    {
        await using var host = new ExcelHost();
        host.Write("Greeting.xlsx", Greeting());
        Sample(host, "Greeting", """{"Name":"Ada","Count":3,"Nmae":"typo"}""");

        var result = await Verify(host);

        Assert.False(result.Succeeded);
        Assert.Contains("Nmae", result.ToString());
    }

    [Fact]
    public async Task A_formula_that_gives_an_error_fails()
    {
        await using var host = new ExcelHost();
        host.Write("Broken.xlsx", Templates.Sheet(ws => { ws.Cell("A1").Value = "{{Name}}"; ws.Cell("A2").FormulaA1 = "1/0"; }));
        Sample(host, "Broken", """{"Name":"x"}""");

        var result = await Verify(host);

        Assert.False(result.Succeeded);
        Assert.Contains("#DIV/0!", result.ToString());
    }

    [Fact]
    public async Task A_report_without_a_sample_fails_unless_that_is_allowed_and_then_is_skipped_not_passed()
    {
        await using var host = new ExcelHost();
        host.Write("Greeting.xlsx", Greeting());

        var strict = await Verify(host);
        var lenient = await Verify(host, o => o.RequireSampleData = false);

        Assert.False(strict.Succeeded);
        Assert.Contains("no sample data", strict.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.False(lenient.Succeeded);                           // everything skipped: nothing was checked
        Assert.True(lenient.Reports[0].Skipped);
    }

    [Fact]
    public async Task A_defined_name_that_nothing_uses_is_a_warning_and_does_not_fail()
    {
        await using var host = new ExcelHost();
        host.Write("Names.xlsx", Templates.Sheet(ws =>
        {
            ws.Cell("A1").Value = "{{Name}}";
            ws.Cell("A2").Value = 5;
            ws.Cell("A3").FormulaA1 = "Used*2";
            ws.Workbook.DefinedNames.Add("Used", "S!$A$2");
            ws.Workbook.DefinedNames.Add("Orphan", "S!$A$2");
        }));
        Sample(host, "Names", """{"Name":"x"}""");

        var result = await Verify(host);

        result.EnsureSucceeded();
        var warnings = result.Reports[0].Warnings;
        Assert.Contains(warnings, w => w.Contains("Orphan"));
        Assert.DoesNotContain(warnings, w => w.Contains("'Used'"));
        Assert.Contains("Orphan", result.ToString());
    }

    // ---- golden files ---------------------------------------------------------------------------------------------------

    private static async Task<byte[]> RenderGreeting(ExcelHost host, string json) =>
        await host.Engine.RenderExcelFromJsonAsync("Greeting.xlsx", json);

    [Fact]
    public async Task A_workbook_that_matches_its_expected_file_passes_and_a_changed_one_fails()
    {
        await using var host = new ExcelHost();
        host.Write("Greeting.xlsx", Greeting());
        Sample(host, "Greeting", """{"Name":"Ada","Count":3}""");
        host.Write("Greeting.expected.xlsx", await RenderGreeting(host, """{"Name":"Ada","Count":3}"""));

        (await Verify(host, o => o.CompareGoldenFiles = true)).EnsureSucceeded();

        host.Write("Greeting.expected.xlsx", await RenderGreeting(host, """{"Name":"Grace","Count":3}"""));
        var changed = await Verify(host, o => o.CompareGoldenFiles = true);

        Assert.False(changed.Succeeded);
        Assert.Contains("A1", changed.ToString());
        Assert.Contains("Hello Ada", changed.ToString());
        (await Verify(host)).EnsureSucceeded();                    // off by default
    }

    [Fact]
    public async Task A_missing_expected_file_fails_when_comparing_and_is_not_a_report()
    {
        await using var host = new ExcelHost();
        host.Write("Greeting.xlsx", Greeting());
        Sample(host, "Greeting", """{"Name":"Ada","Count":3}""");

        var result = await Verify(host, o => o.CompareGoldenFiles = true);
        Assert.False(result.Succeeded);
        Assert.Contains("Greeting.expected.xlsx", result.ToString());

        host.Write("Greeting.expected.xlsx", await RenderGreeting(host, """{"Name":"Ada","Count":3}"""));
        Assert.DoesNotContain(host.Services.GetService(typeof(IReportCatalog)) is IReportCatalog c ? c.GetReports() : [],
            r => r.RelativePath.EndsWith(".expected.xlsx"));
    }

    // ---- streaming exports ----------------------------------------------------------------------------------------------

    private static void Export(ExcelHost host, string sample)
    {
        host.Write("Rows.xlsx", Templates.Sheet(ws =>
        {
            ws.Cell("A1").Value = "Name"; ws.Cell("B1").Value = "Qty";
            ws.Cell("A2").Value = "{{Name}}"; ws.Cell("B2").Value = "{{Qty}}";
        }, "Export"));
        File.WriteAllText(Path.Combine(host.Root, "Rows.xlsx.meta.json"), """{ "mode": "stream" }""");
        File.WriteAllText(Path.Combine(host.Root, "Rows.sample.json"), sample);
    }

    [Fact]
    public async Task A_streaming_export_is_verified_by_exporting_its_sample_rows()
    {
        await using var host = new ExcelHost();
        Export(host, """[ { "Name": "Pen", "Qty": 3 }, { "Name": "=1+1", "Qty": 4 } ]""");

        (await Verify(host)).EnsureSucceeded();
    }

    [Theory]
    [InlineData("""{ "Name": "Pen", "Qty": 3 }""", "array of rows")]
    [InlineData("""[ { "Name": "Pen" } ]""", "Qty")]
    [InlineData("not json", "not valid JSON")]
    public async Task A_streaming_export_whose_sample_does_not_fit_fails(string sample, string expected)
    {
        await using var host = new ExcelHost();
        Export(host, sample);

        var result = await Verify(host);

        Assert.False(result.Succeeded);
        Assert.Contains(expected, result.ToString());
    }

    // ---- external content -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("xl/vbaProject.bin")]
    [InlineData("xl/externalLinks/externalLink1.xml")]
    [InlineData("xl/embeddings/oleObject1.bin")]
    public void Macros_external_links_and_embedded_objects_are_refused(string part)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            zip.CreateEntry(part).Open().Dispose();

        var findings = ExcelVerification.ExternalContent(stream.ToArray()).ToList();

        Assert.Equal("external-part", Assert.Single(findings).Code);
    }

    [Fact]
    public void A_relationship_to_somewhere_else_is_refused_but_a_hyperlink_is_not()
    {
        static byte[] Package(string relationships)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var writer = new StreamWriter(zip.CreateEntry("xl/worksheets/_rels/sheet1.xml.rels").Open());
                writer.Write($"<Relationships>{relationships}</Relationships>");
            }
            return stream.ToArray();
        }

        Assert.Empty(ExcelVerification.ExternalContent(Package(
            """<Relationship Id="r1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink" Target="https://example.com" TargetMode="External"/>""")));
        Assert.Single(ExcelVerification.ExternalContent(Package(
            """<Relationship Id="r1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/oleObject" Target="file:///c:/x" TargetMode="External"/>""")));
    }
}
