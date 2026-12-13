using System.IO.Compression;
using static AspNet.Core.ReportForge.Excel.Tests.Xlsx;

namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class TemplateInspectorTests
{
    private static ExcelLimits Limits(Action<ExcelReportOptions>? change = null)
    {
        var options = new ExcelReportOptions();
        change?.Invoke(options);
        return ExcelLimits.From(options);
    }

    private static TemplateInspection Inspect(byte[] xlsx, Action<ExcelReportOptions>? change = null) =>
        new TemplatePackageInspector(Limits(change)).Inspect(xlsx);

    private static ReportTemplateException Rejected(byte[] xlsx, Action<ExcelReportOptions>? change = null) =>
        Assert.Throws<ReportTemplateException>(() => Inspect(xlsx, change));

    private static string Messages(ReportTemplateException e) => string.Join("\n", e.Problems.Select(p => p.Message));

    // ---- what is accepted --------------------------------------------------------------------------------------------

    [Fact]
    public void A_plain_workbook_is_accepted_and_described()
    {
        var result = Inspect(Clean());

        Assert.Equal(["Sheet"], result.SheetNames);
        Assert.Empty(result.HiddenSheets);
        Assert.True(result.UncompressedBytes > 0);
    }

    [Fact]
    public void A_workbook_with_what_designers_use_is_accepted_and_its_hidden_sheet_is_reported()
    {
        var result = Inspect(Rich());

        Assert.Equal(["Data", "Hid"], result.SheetNames);
        Assert.Equal(["Hid"], result.HiddenSheets);
    }

    [Fact]
    public void A_link_a_person_can_click_is_allowed()
    {
        var withMail = Edit(Clean(), z => AddRelationship(z, "xl/worksheets/_rels/sheet1.xml.rels",
            RelBase + "hyperlink", "mailto:sales@example.com", external: true));

        Inspect(withMail);
    }

    // ---- not a workbook ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void Something_that_is_not_a_zip_file_is_rejected(int length)
    {
        var junk = new byte[length];
        new Random(1).NextBytes(junk);

        Assert.Contains("not a valid .xlsx", Messages(Rejected(junk)));
    }

    [Fact]
    public void A_truncated_workbook_is_rejected()
    {
        var whole = Clean();

        Assert.Throws<ReportTemplateException>(() => Inspect(whole[..(whole.Length / 2)]));
    }

    [Fact]
    public void A_zip_without_content_types_is_rejected()
    {
        var error = Rejected(Zip(("hello.txt", "hi")));

        Assert.Contains("[Content_Types].xml", Messages(error));
    }

    [Fact]
    public void A_zip_with_content_types_but_no_workbook_is_rejected()
    {
        var error = Rejected(Zip(("[Content_Types].xml",
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"xml\" ContentType=\"application/xml\"/></Types>")));

        Assert.Contains("no workbook part", Messages(error));
    }

    // ---- limits ------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_template_over_the_size_limit_is_rejected_before_it_is_opened()
    {
        var error = Assert.Throws<ReportLimitExceededException>(() => Inspect(Clean(), o => o.MaxTemplateBytes = 100));

        Assert.Equal("MaxTemplateBytes", error.Limit);
    }

    [Fact]
    public void Too_many_files_inside_is_rejected()
    {
        var many = Edit(Clean(), z => { for (var i = 0; i < 20; i++) Put(z, $"docProps/f{i}.xml", "<a/>"); });

        var error = Assert.Throws<ReportLimitExceededException>(() => Inspect(many, o => o.MaxTemplateEntries = 10));

        Assert.Equal("MaxTemplateEntries", error.Limit);
    }

    [Fact]
    public void A_workbook_with_too_many_sheets_is_rejected()
    {
        var error = Assert.Throws<ReportLimitExceededException>(() => Inspect(Rich(), o => o.MaxSheets = 1));

        Assert.Equal("MaxSheets", error.Limit);
    }

    [Fact]
    public void A_zip_bomb_stops_at_the_unpacked_size_limit_without_unpacking_it_all()
    {
        var bomb = Edit(Clean(), z => Put(z, "xl/theme/bomb.xml", Bloat(30_000_000)));
        Assert.True(bomb.Length < 100_000, "the fixture should be small when packed");

        // The ratio check would stop it first, so it is relaxed here to show that the size limit holds on its own.
        var error = Assert.Throws<ReportLimitExceededException>(() =>
            Inspect(bomb, o => { o.MaxTemplateUncompressedBytes = 4_000_000; o.MaxTemplateCompressionRatio = 10_000; }));

        Assert.Equal("MaxTemplateUncompressedBytes", error.Limit);
    }

    [Fact]
    public void With_the_default_limits_a_zip_bomb_is_stopped_after_a_small_part_of_it()
    {
        var bomb = Edit(Clean(), z => Put(z, "xl/theme/bomb.xml", Bloat(30_000_000)));

        var error = Assert.Throws<ReportLimitExceededException>(() => Inspect(bomb));

        Assert.StartsWith("MaxTemplateCompressionRatio", error.Limit);
    }

    [Fact]
    public void A_file_that_packs_far_better_than_real_data_is_rejected_by_its_ratio()
    {
        var squeezed = Edit(Clean(), z => Put(z, "xl/theme/squeezed.xml", Bloat(3_000_000)));

        var error = Assert.Throws<ReportLimitExceededException>(() => Inspect(squeezed));   // default limits are far above 3 MB

        Assert.StartsWith("MaxTemplateCompressionRatio", error.Limit);
    }

    [Fact]
    public void A_zip_that_lies_about_its_unpacked_size_is_still_rejected()
    {
        var bomb = Edit(Clean(), z => Put(z, "xl/theme/bomb.xml", Bloat(30_000_000)));
        // Overwrite the unpacked size, in the central directory and the file's own header, with a small number.
        for (var i = 0; i < bomb.Length - 30; i++)
        {
            if (bomb[i] == 0x50 && bomb[i + 1] == 0x4B && bomb[i + 2] == 0x01 && bomb[i + 3] == 0x02) BitConverter.GetBytes(100u).CopyTo(bomb, i + 24);
            if (bomb[i] == 0x50 && bomb[i + 1] == 0x4B && bomb[i + 2] == 0x03 && bomb[i + 3] == 0x04) BitConverter.GetBytes(100u).CopyTo(bomb, i + 22);
        }

        Assert.ThrowsAny<ReportExcelException>(() => Inspect(bomb, o => o.MaxTemplateUncompressedBytes = 4_000_000));
    }

    // ---- names inside the zip ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("xl/../../evil.xml")]
    [InlineData("../evil.xml")]
    [InlineData("/etc/evil.xml")]
    [InlineData("C:/evil.xml")]
    [InlineData("xl\\evil.xml")]
    [InlineData("xl/./evil.xml")]
    public void A_file_named_to_land_outside_the_template_is_rejected(string name)
    {
        var hostile = Edit(Clean(), z => Put(z, name, "<a/>"));

        var error = Rejected(hostile);

        Assert.Contains(error.Problems, p => p.Message.Contains("not allowed") || p.Message.Contains("outside"));
    }

    [Fact]
    public void The_same_file_name_twice_is_rejected_because_parsers_would_disagree_about_it()
    {
        var twice = Edit(Clean(), z =>
        {
            z.CreateEntry("docProps/dup.xml").Open().Dispose();
            z.CreateEntry("docProps/DUP.xml").Open().Dispose();
        });

        Assert.Contains("appears twice", Messages(Rejected(twice)));
    }

    // ---- xml ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("xl/styles.xml")]
    [InlineData("docProps/app.xml")]
    [InlineData("xl/workbook.xml")]
    [InlineData("_rels/.rels")]
    public void A_part_with_a_DOCTYPE_is_rejected_whatever_it_defines(string part)
    {
        var xxe = Edit(Clean(), z => Put(z, part,
            "<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;\"><!ENTITY f SYSTEM \"file:///etc/passwd\">]><x>&b;&f;</x>"));

        Assert.Contains("DOCTYPE", Messages(Rejected(xxe)));
    }

    [Fact]
    public void A_part_that_is_not_well_formed_is_rejected()
    {
        var broken = Edit(Clean(), z => Put(z, "xl/styles.xml", "<styleSheet><oops></styleSheet>"));

        Assert.Contains("not well-formed", Messages(Rejected(broken)));
    }

    // ---- content that must not be there ------------------------------------------------------------------------------

    [Fact]
    public void Macros_are_rejected()
    {
        var macro = Edit(Clean(), z =>
        {
            Put(z, "xl/vbaProject.bin", new byte[] { 1, 2, 3 });
            OverrideType(z, "/xl/vbaProject.bin", "application/vnd.ms-office.vbaProject");
            OverrideType(z, "/xl/workbook.xml", "application/vnd.ms-excel.sheet.macroEnabled.main+xml");
        });

        Assert.Contains("Macros are not allowed", Messages(Rejected(macro)));
    }

    [Fact]
    public void Links_to_other_workbooks_are_rejected()
    {
        var linked = Edit(Clean(), z =>
        {
            Put(z, "xl/externalLinks/externalLink1.xml", "<externalLink/>");
            OverrideType(z, "/xl/externalLinks/externalLink1.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.externalLink+xml");
            AddRelationship(z, "xl/_rels/workbook.xml.rels", RelBase + "externalLink", "externalLinks/externalLink1.xml");
        });

        var messages = Messages(Rejected(linked));

        Assert.Contains("Links to other workbooks are not allowed", messages);
    }

    [Fact]
    public void Embedded_objects_are_rejected()
    {
        var ole = Edit(Clean(), z =>
        {
            Put(z, "xl/embeddings/oleObject1.bin", new byte[] { 9, 9 });
            OverrideType(z, "/xl/embeddings/oleObject1.bin", "application/vnd.openxmlformats-officedocument.oleObject");
        });

        Assert.Contains("Embedded objects are not allowed", Messages(Rejected(ole)));
    }

    [Theory]
    [InlineData("/xl/connections.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.connections+xml", "Data connections")]
    [InlineData("/xl/queryTables/queryTable1.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.queryTable+xml", "Data connections")]
    [InlineData("/xl/activeX/activeX1.xml", "application/vnd.ms-office.activeX+xml", "ActiveX")]
    [InlineData("/xl/ctrlProps/ctrlProp1.xml", "application/vnd.ms-excel.controlproperties+xml", "Form controls")]
    [InlineData("/xl/pivotTables/pivotTable1.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.pivotTable+xml", "Pivot tables")]
    [InlineData("/xl/slicers/slicer1.xml", "application/vnd.ms-excel.slicer+xml", "Slicers")]
    [InlineData("/xl/media/x.svg", "image/svg+xml", "SVG")]
    [InlineData("/xl/media/x.emf", "image/x-emf", "EMF")]
    public void Each_kind_of_content_that_is_not_allowed_is_named(string part, string contentType, string expected)
    {
        var file = Edit(Clean(), z =>
        {
            Put(z, part.TrimStart('/'), "<a/>");
            OverrideType(z, part, contentType);
        });

        Assert.Contains(expected, Messages(Rejected(file)));
    }

    [Fact]
    public void A_part_of_a_type_nobody_listed_is_rejected_rather_than_trusted()
    {
        var odd = Edit(Clean(), z =>
        {
            Put(z, "xl/odd/thing.xml", "<a/>");
            OverrideType(z, "/xl/odd/thing.xml", "application/vnd.example.unknown+xml");
        });

        Assert.Contains("not supported", Messages(Rejected(odd)));
    }

    [Fact]
    public void A_part_without_a_content_type_is_rejected()
    {
        var untyped = Edit(Clean(), z => Put(z, "xl/odd/thing.zzz", "data"));

        Assert.Contains("no content type", Messages(Rejected(untyped)));
    }

    // ---- links to the outside ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("image", "http://attacker.example/pixel.png")]
    [InlineData("oleObject", "file:///c:/windows/system.ini")]
    [InlineData("attachedTemplate", "http://attacker.example/t.dotm")]
    [InlineData("externalLinkPath", "\\\\attacker\\share\\book.xlsx")]
    [InlineData("hyperlink", "file:///c:/windows/system.ini")]
    [InlineData("hyperlink", "javascript:alert(1)")]
    [InlineData("hyperlink", "ftp://attacker.example/x")]
    [InlineData("hyperlink", "not a uri")]
    public void A_template_that_would_fetch_or_open_something_outside_itself_is_rejected(string type, string target)
    {
        var hostile = Edit(Rich(), z => AddRelationship(z, "xl/worksheets/_rels/sheet1.xml.rels", RelBase + type, target, external: true));

        var error = Assert.Throws<ReportTemplateException>(() => Inspect(hostile));

        // Rejected for this relationship, not for something else in the file.
        Assert.Contains(error.Problems, p => p.Message.Contains("sheet1.xml.rels"));
    }

    // ---- reporting ---------------------------------------------------------------------------------------------------

    [Fact]
    public void Every_problem_is_reported_together()
    {
        var bad = Edit(Clean(), z =>
        {
            Put(z, "xl/vbaProject.bin", new byte[] { 1 });
            OverrideType(z, "/xl/vbaProject.bin", "application/vnd.ms-office.vbaProject");
            Put(z, "xl/connections.xml", "<connections/>");
            OverrideType(z, "/xl/connections.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.connections+xml");
            Put(z, "xl/styles.xml", "<!DOCTYPE x []><x/>");
        });

        var messages = Messages(Rejected(bad));

        Assert.Contains("Macros", messages);
        Assert.Contains("Data connections", messages);
        Assert.Contains("DOCTYPE", messages);
    }

    [Fact]
    public void Messages_name_files_but_never_carry_their_contents()
    {
        var secret = "TOP-SECRET-VALUE";
        var bad = Edit(Clean(), z => Put(z, "xl/styles.xml", $"<!DOCTYPE x []><x>{secret}</x>"));

        Assert.DoesNotContain(secret, Messages(Rejected(bad)));
    }

    [Fact]
    public void A_file_named_to_escape_is_never_written_anywhere()
    {
        var name = $"evil-{Guid.NewGuid():N}.xml";
        var hostile = Edit(Clean(), z => Put(z, "../" + name, "<a/>"));

        Assert.Throws<ReportTemplateException>(() => Inspect(hostile));

        // The inspector takes bytes and opens no files, so there is nowhere a name could land. Look in the likely places anyway.
        Assert.False(File.Exists(Path.GetFullPath(name)));
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "..", name)));
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), name)));
    }
}
