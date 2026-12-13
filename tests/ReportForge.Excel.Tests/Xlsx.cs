using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;

namespace AspNet.Core.ReportForge.Excel.Tests;

/// <summary>Builds .xlsx files for tests: real ones from ClosedXML, and hostile ones made by changing them. No binary files in the repository.</summary>
internal static class Xlsx
{
    public static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    public static byte[] Save(XLWorkbook workbook)
    {
        using var ms = new MemoryStream();
        workbook.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>One sheet with a few cells.</summary>
    public static byte[] Clean()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Sheet");
        ws.Cell("A1").Value = "Report for {{Customer}}";
        ws.Cell("A2").Value = "{{#Items}}";
        ws.Cell("A3").Value = "{{Items.Name}}";
        ws.Cell("A4").Value = "{{/Items}}";
        return Save(wb);
    }

    /// <summary>Everything a designer is likely to use: a hidden sheet, comment, link, conditional format, validation, table, picture, name, print area.</summary>
    public static byte[] Rich()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Data");
        wb.AddWorksheet("Hid").Visibility = XLWorksheetVisibility.Hidden;
        ws.Cell("A1").Value = "x";
        ws.Cell("A1").CreateComment().AddText("note");
        ws.Cell("A2").SetHyperlink(new XLHyperlink(new Uri("https://example.com/")));
        ws.Cell("A3").Value = 1;
        ws.Cell("A3").AddConditionalFormat().WhenGreaterThan(1).Fill.SetBackgroundColor(XLColor.Red);
        ws.Cell("A4").CreateDataValidation().WholeNumber.Between(1, 5);
        ws.Range("B1:C3").CreateTable("T1");
        using (var png = new MemoryStream(TinyPng)) ws.AddPicture(png).MoveTo(ws.Cell("E2"));
        wb.DefinedNames.Add("N", "Data!$A$1");
        ws.PageSetup.PrintAreas.Add("A1:C3");
        return Save(wb);
    }

    /// <summary>Opens a copy of the file as a zip, lets the test change it, and returns the result.</summary>
    public static byte[] Edit(byte[] xlsx, Action<ZipArchive> change)
    {
        var ms = new MemoryStream();
        ms.Write(xlsx);
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true)) change(zip);
        return ms.ToArray();
    }

    public static void Put(ZipArchive zip, string name, string content) => Put(zip, name, Encoding.UTF8.GetBytes(content));

    public static void Put(ZipArchive zip, string name, byte[] content)
    {
        zip.GetEntry(name)?.Delete();
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        stream.Write(content);
    }

    public static string Read(ZipArchive zip, string name)
    {
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    public static void OverrideType(ZipArchive zip, string partName, string contentType)
    {
        var types = Read(zip, "[Content_Types].xml");
        Put(zip, "[Content_Types].xml", types.Replace("</Types>", $"<Override PartName=\"{partName}\" ContentType=\"{contentType}\" /></Types>"));
    }

    /// <summary>Adds a relationship to a .rels part, creating the part when the file has none.</summary>
    public static void AddRelationship(ZipArchive zip, string relsPart, string type, string target, bool external = false)
    {
        var item = $"<Relationship Type=\"{type}\" Target=\"{target}\"{(external ? " TargetMode=\"External\"" : "")} Id=\"rIdTest{Guid.NewGuid():N}\" />";
        var existing = zip.GetEntry(relsPart) is null
            ? "<?xml version=\"1.0\" encoding=\"utf-8\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"></Relationships>"
            : Read(zip, relsPart);
        Put(zip, relsPart, existing.Replace("</Relationships>", item + "</Relationships>"));
    }

    public const string RelBase = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

    /// <summary>A zip with these entries and nothing else.</summary>
    public static byte[] Zip(params (string Name, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in entries)
            {
                using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                stream.Write(Encoding.UTF8.GetBytes(content));
            }
        return ms.ToArray();
    }

    /// <summary>Well-formed XML that unpacks to about <paramref name="bytes"/> bytes and packs to almost nothing.</summary>
    public static string Bloat(int bytes) => "<r>" + new string('a', bytes) + "</r>";
}
