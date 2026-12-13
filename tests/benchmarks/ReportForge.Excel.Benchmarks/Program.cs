using AspNet.Core.ReportForge;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Run by hand or by the manual workflow, never by the pull request build:
//   dotnet run -c Release --project tests/benchmarks/ReportForge.Excel.Benchmarks -- --filter "*"
// Add --job short for a quick look. Results are in BenchmarkDotNet.Artifacts/; baseline.md holds the numbers we compare against.
BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);

public sealed record Line(string Name, int Qty, decimal Price, DateTime Date);

/// <summary>The scenarios of the design (section 7.1): a template with a repeating row, and a streaming export.</summary>
public abstract class ExcelHostBase
{
    private WebApplication _app = null!;
    protected DirectoryInfo Folder { get; private set; } = null!;
    protected IExcelReportEngine Documents { get; private set; } = null!;
    protected IExcelExportEngine Exports { get; private set; } = null!;

    [GlobalSetup]
    public void Setup()
    {
        Folder = Directory.CreateTempSubdirectory("reportforge-bench-");
        var reports = Directory.CreateDirectory(Path.Combine(Folder.FullName, "Reports")).FullName;

        using (var book = new XLWorkbook())
        {
            var sheet = book.AddWorksheet("Report");
            sheet.Cell("A1").Value = "{{Title}}";
            sheet.Cell("A2").Value = "{{#Lines}}";
            sheet.Cell("A3").Value = "{{Lines.Name}}"; sheet.Cell("B3").Value = "{{Lines.Qty}}";
            sheet.Cell("C3").Value = "{{Lines.Price}}"; sheet.Cell("D3").Value = "{{Lines.Date}}";
            sheet.Range("A3:D3").Style.Border.BottomBorder = XLBorderStyleValues.Thin;
            sheet.Cell("A4").Value = "{{/Lines}}";
            book.SaveAs(Path.Combine(reports, "Document.xlsx"));
        }
        using (var book = new XLWorkbook())
        {
            var sheet = book.AddWorksheet("Export");
            string[] columns = ["Name", "Qty", "Price", "Date", "A", "B", "C", "D", "E", "F"];
            for (var c = 0; c < columns.Length; c++) { sheet.Cell(1, c + 1).Value = columns[c]; sheet.Cell(2, c + 1).Value = "{{" + columns[c] + "}}"; }
            book.SaveAs(Path.Combine(reports, "Export.xlsx"));
        }
        File.WriteAllText(Path.Combine(reports, "Export.xlsx.meta.json"), """{ "mode": "stream" }""");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = Folder.FullName });
        builder.Logging.ClearProviders();
        // Limits raised so that the sizes being measured are allowed.
        builder.Services.AddReportForge().AddExcelReports(o =>
        {
            o.MaxRows = 1_000_000; o.MaxCells = 20_000_000; o.MaxOutputBytes = 900L * 1024 * 1024; o.RenderTimeout = TimeSpan.FromMinutes(10);
        });
        _app = builder.Build();
        Documents = _app.Services.GetRequiredService<IExcelReportEngine>();
        Exports = _app.Services.GetRequiredService<IExcelExportEngine>();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Folder.Delete(recursive: true);
    }

}

/// <summary>A template with one repeating row, filled from a typed list, kept whole in memory.</summary>
[MemoryDiagnoser]
public class DocumentBenchmarks : ExcelHostBase
{
    private List<Line> _lines = [];

    [Params(1_000, 10_000, 100_000)]
    public int Rows { get; set; }

    [IterationSetup]
    public void MakeLines() =>
        _lines = [.. Enumerable.Range(0, Rows).Select(i => new Line("Item " + i, i % 50, i / 4m, new DateTime(2026, 1, 1).AddMinutes(i)))];

    [Benchmark]
    public async Task<long> Render()
    {
        using var output = new MemoryStream();
        await Documents.RenderExcelToStreamAsync("Document.xlsx", output, new { Title = "Benchmark", Lines = _lines });
        return output.Length;
    }

}

/// <summary>Rows through the streaming engine, 10 columns, written to a file.</summary>
[MemoryDiagnoser]
public class ExportBenchmarks : ExcelHostBase
{
    [Params(100_000, 500_000)]
    public int Rows { get; set; }

    [Benchmark]
    public async Task<long> Export()
    {
        var path = Path.Combine(Folder.FullName, "export.xlsx");
        await using (var file = File.Create(path))
            await Exports.ExportAsync("Export.xlsx", Generate(Rows), file);
        return new FileInfo(path).Length;
    }

    private static async IAsyncEnumerable<Dictionary<string, object?>> Generate(int count)
    {
        for (var i = 0; i < count; i++)
        {
            yield return new Dictionary<string, object?>(10)
            {
                ["Name"] = "Item " + i, ["Qty"] = i % 50, ["Price"] = i / 4m, ["Date"] = new DateTime(2026, 1, 1).AddMinutes(i),
                ["A"] = "text " + i, ["B"] = i, ["C"] = i * 1.5, ["D"] = "x", ["E"] = i % 2 == 0, ["F"] = "y" + i,
            };
            if (i % 1000 == 0) await Task.Yield();
        }
    }
}
