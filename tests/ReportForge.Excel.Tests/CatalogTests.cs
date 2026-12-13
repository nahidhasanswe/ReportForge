using Microsoft.Extensions.DependencyInjection;
using AspNet.Core.ReportForge.Discovery;

namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class CatalogTests : IAsyncLifetime
{
    private readonly ExcelHost _host = new();
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private IReportCatalog Catalog => _host.Services.GetRequiredService<IReportCatalog>();
    private FileSystemReportCatalog Concrete => (FileSystemReportCatalog)Catalog;

    [Fact]
    public void Workbooks_are_listed_as_Excel_reports_beside_Razor_ones_in_path_order()
    {
        _host.Write("Sales/Monthly.xlsx", Templates.Table());
        _host.Write("Sales/Invoice.cshtml", System.Text.Encoding.UTF8.GetBytes("<p>hi</p>"));
        _host.Write("Alpha.xlsx", Templates.Table());

        var reports = Catalog.GetReports();

        Assert.Equal(["Alpha.xlsx", "Sales/Invoice.cshtml", "Sales/Monthly.xlsx"], reports.Select(r => r.RelativePath).ToArray());
        Assert.Equal([ReportFormat.Excel, ReportFormat.Html, ReportFormat.Excel], reports.Select(r => r.Format).ToArray());
        Assert.Equal("Monthly", reports[2].DisplayName);
        Assert.Null(reports[2].Layout);
    }

    [Fact]
    public void A_workbook_has_its_sample_JSON_beside_it()
    {
        _host.Write("Sales/Monthly.xlsx", Templates.Table());
        _host.Write("Sales/Monthly.sample.json", "{}"u8.ToArray());

        Assert.Equal("Sales/Monthly.sample.json", Catalog.GetReports().Single().SampleJsonPath);
    }

    [Theory]
    [InlineData("~$Monthly.xlsx")]
    [InlineData("Sales/~$Monthly.xlsx")]
    [InlineData("_Layouts/Part.xlsx")]
    [InlineData("Sales/_draft.xlsx")]
    [InlineData(".hidden/R.xlsx")]
    [InlineData(".R.xlsx")]
    [InlineData("Notes.xlsm")]
    [InlineData("Data.xls")]
    [InlineData("Data.csv")]
    public void Lock_files_hidden_names_and_other_formats_are_not_reports(string path)
    {
        _host.Write(path, Templates.Table());

        Assert.Empty(Catalog.GetReports());
    }

    [Fact]
    public void The_extension_is_matched_in_any_letter_case_and_the_file_is_kept_as_named()
    {
        _host.Write("Report.XLSX", Templates.Table());

        Assert.Equal("Report.XLSX", Catalog.GetReports().Single().RelativePath);
    }

    [Fact]
    public void Contains_follows_the_same_rules_for_workbooks()
    {
        _host.Write("Sales/Monthly.xlsx", Templates.Table());
        _host.Write("~$Open.xlsx", Templates.Table());
        _host.Write("_Hidden/R.xlsx", Templates.Table());

        Assert.True(Concrete.Contains("Sales/Monthly.xlsx"));
        Assert.False(Concrete.Contains("sales/monthly.xlsx"));       // the name as it is on disk
        Assert.False(Concrete.Contains("~$Open.xlsx"));
        Assert.False(Concrete.Contains("_Hidden/R.xlsx"));
        Assert.False(Concrete.Contains("Missing.xlsx"));
        Assert.False(Concrete.Contains("../Sales/Monthly.xlsx"));
        Assert.False(Concrete.Contains("Sales/Monthly.xlsm"));
    }

    [Fact]
    public async Task Without_the_Excel_package_workbooks_are_not_listed()
    {
        var temp = Directory.CreateTempSubdirectory("reportforge-core-");
        try
        {
            var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(
                new Microsoft.AspNetCore.Builder.WebApplicationOptions { ContentRootPath = temp.FullName });
            builder.Services.AddReportForge();
            Directory.CreateDirectory(Path.Combine(temp.FullName, "Reports"));
            File.WriteAllBytes(Path.Combine(temp.FullName, "Reports", "R.xlsx"), Templates.Table());
            await using var app = builder.Build();

            Assert.Empty(app.Services.GetRequiredService<IReportCatalog>().GetReports());
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task A_change_to_a_workbook_is_reported_by_the_watcher()
    {
        var path = _host.Write("R.xlsx", Templates.Table());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var changes = Catalog.WatchAsync(cts.Token).GetAsyncEnumerator(cts.Token);
        var next = changes.MoveNextAsync().AsTask();

        await Task.Delay(500);
        File.WriteAllBytes(path, Templates.TwoSheets());

        Assert.True(await next);
        Assert.Contains("R.xlsx", changes.Current.Added.Concat(changes.Current.Modified));
        await changes.DisposeAsync();
    }

    [Fact]
    public void The_new_format_property_does_not_change_how_descriptors_compare_or_construct()
    {
        var plain = new ReportDescriptor("a.cshtml", "a", null, null);

        Assert.Equal(ReportFormat.Html, plain.Format);
        Assert.Equal(plain, new ReportDescriptor("a.cshtml", "a", null, null) { Format = ReportFormat.Html });
        Assert.NotEqual(plain, plain with { Format = ReportFormat.Excel });
    }
}
