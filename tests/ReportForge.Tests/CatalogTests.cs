using Microsoft.Extensions.DependencyInjection;

namespace AspNet.Core.ReportForge.Tests;

public sealed class CatalogTests : IAsyncLifetime
{
    private readonly ReportFixture _fixture = new();
    private IReportCatalog Catalog => _fixture.Services.GetRequiredService<IReportCatalog>();

    public Task InitializeAsync() => _fixture.InitializeAsync();
    public Task DisposeAsync() => _fixture.DisposeAsync();

    private IEnumerable<string> Paths => Catalog.GetReports().Select(r => r.RelativePath);

    [Fact]
    public void Lists_reports_but_not_layouts_partials_or_hidden_files()
    {
        _fixture.Write(".hidden/Secret.cshtml", "x");
        _fixture.Write("_Drafts/Draft.cshtml", "x");
        _fixture.Write("notes.txt", "x");

        Assert.Equal(["ByName.cshtml", "Dynamic.cshtml", "Invoice/Invoice.cshtml"], Paths);
    }

    [Theory]
    [InlineData("Dynamic.cshtml")]
    [InlineData("Invoice/Invoice.cshtml")]
    [InlineData("dynamic.cshtml")]
    [InlineData("Invoice\\Invoice.cshtml")]
    [InlineData("./Dynamic.cshtml")]
    [InlineData("_Layouts/_Main.cshtml")]
    [InlineData("Invoice/_Local.cshtml")]
    [InlineData(".hidden/Secret.cshtml")]
    [InlineData("Missing.cshtml")]
    [InlineData("Invoice")]
    [InlineData("../x.cshtml")]
    [InlineData("")]
    public void Knows_a_report_without_listing_them_all(string name)
    {
        _fixture.Write(".hidden/Secret.cshtml", "x");
        var catalog = (Discovery.FileSystemReportCatalog)Catalog;

        Assert.Equal(Paths.Contains(name), catalog.Contains(name));
    }

    [Fact]
    public void Describes_layout_and_sample()
    {
        _fixture.Write("Invoice/Invoice.sample.json", "{}");

        var invoice = Catalog.GetReports().Single(r => r.RelativePath == "Invoice/Invoice.cshtml");
        var dynamic = Catalog.GetReports().Single(r => r.RelativePath == "Dynamic.cshtml");

        Assert.Equal(new ReportDescriptor(
            "Invoice/Invoice.cshtml", "Invoice", "../_Layouts/_Main.cshtml", "Invoice/Invoice.sample.json"), invoice);
        Assert.Null(dynamic.Layout);
        Assert.Null(dynamic.SampleJsonPath);
    }

    [Fact]
    public void Ignores_a_layout_that_is_commented_out()
    {
        _fixture.Write("Commented.cshtml", "@* Layout = \"_Old\"; *@\n@{ Layout = \"_Main\"; }");

        Assert.Equal("_Main", Catalog.GetReports().Single(r => r.DisplayName == "Commented").Layout);
    }

    [Fact]
    public void Reflects_adding_renaming_and_deleting_at_once()
    {
        _fixture.Write("New/Report.cshtml", "x");
        Assert.Contains("New/Report.cshtml", Paths);

        Directory.Move(Path.Combine(_fixture.Root, "New"), Path.Combine(_fixture.Root, "Renamed"));
        Assert.Contains("Renamed/Report.cshtml", Paths);
        Assert.DoesNotContain("New/Report.cshtml", Paths);

        File.Delete(Path.Combine(_fixture.Root, "Renamed", "Report.cshtml"));
        Assert.DoesNotContain("Renamed/Report.cshtml", Paths);
    }

    [Fact]
    public void Does_not_list_links_that_leave_the_directory()
    {
        if (OperatingSystem.IsWindows()) return;
        var outside = Directory.CreateTempSubdirectory("reportforge-outside-");
        try
        {
            File.WriteAllText(Path.Combine(outside.FullName, "Out.cshtml"), "x");
            File.CreateSymbolicLink(Path.Combine(_fixture.Root, "Link.cshtml"), Path.Combine(outside.FullName, "Out.cshtml"));
            Directory.CreateSymbolicLink(Path.Combine(_fixture.Root, "Folder"), outside.FullName);

            Assert.DoesNotContain(Paths, p => p.Contains("Link") || p.StartsWith("Folder"));
        }
        finally
        {
            outside.Delete(recursive: true);
        }
    }
}
