namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class TemplateStoreTests : IAsyncLifetime
{
    private readonly ExcelHost _host = new();
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public void A_template_is_found_by_path_in_any_letter_case_and_is_kept()
    {
        _host.Write("Sales/Monthly.xlsx", Templates.Table());
        // Another spelling counts only where the file system itself treats it as the same file (not on Linux).
        if (!File.Exists(Path.Combine(_host.Root, "sales", "monthly.xlsx"))) return;

        var first = _host.Store.Get("Sales/Monthly.xlsx", null);
        var second = _host.Store.Get("sales/monthly.xlsx", null);

        Assert.Same(first, second);
        Assert.Equal(1, _host.Store.CachedTemplates);
    }

    [Fact]
    public void A_changed_file_is_read_again()
    {
        var path = _host.Write("R.xlsx", Templates.Table());
        var before = _host.Store.Get("R.xlsx", null);

        File.WriteAllBytes(path, Templates.TwoSheets());
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-30));

        Assert.NotSame(before, _host.Store.Get("R.xlsx", null));
        Assert.Equal(2, _host.Store.Get("R.xlsx", null).Plan.Sheets.Count);
    }

    [Fact]
    public void A_file_saved_a_moment_ago_is_not_kept()
    {
        _host.Write("R.xlsx", Templates.Table(), settled: false);

        _host.Store.Get("R.xlsx", null);

        Assert.Equal(0, _host.Store.CachedTemplates);
    }

    [Fact]
    public void A_tenants_template_replaces_the_shared_one_for_that_tenant_only()
    {
        _host.Write("R.xlsx", Templates.Table());
        _host.Write("_Tenants/acme/R.xlsx", Templates.TwoSheets());

        Assert.Single(_host.Store.Get("R.xlsx", null).Plan.Sheets);
        Assert.Equal(2, _host.Store.Get("R.xlsx", "acme").Plan.Sheets.Count);
        Assert.Single(_host.Store.Get("R.xlsx", "other").Plan.Sheets);
    }

    [Fact]
    public void A_missing_template_is_not_found()
    {
        Assert.Throws<ReportNotFoundException>(() => _host.Store.Get("Nope.xlsx", null));
    }

    [Theory]
    [InlineData("_Layout")]
    [InlineData("Sales/_partial")]
    [InlineData(".hidden/R")]
    public void Names_that_start_with_an_underscore_or_a_dot_are_not_reports(string name)
    {
        var file = Path.Combine(name.Split('/').Select(p => p).ToArray()) + ".xlsx";
        _host.Write(file, Templates.Table());

        Assert.Throws<ReportNotFoundException>(() => _host.Store.Get(name + ".xlsx", null));
    }

    [Theory]
    [InlineData("../secret")]
    [InlineData("..\\secret")]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\Windows\\x")]
    [InlineData("a/../../b")]
    [InlineData("a\0b")]
    [InlineData("%2e%2e/x")]
    [InlineData("~$R.xlsx")]
    [InlineData("Sales/~$R.xlsx")]
    public void Paths_that_leave_the_reports_directory_are_refused(string path)
    {
        Assert.ThrowsAny<ReportException>(() => _host.Store.Get(path, null));
    }

    [Fact]
    public void A_file_that_is_not_a_workbook_is_refused_as_a_template_problem()
    {
        _host.Write("Bad.xlsx", new byte[] { 1, 2, 3, 4 });

        Assert.ThrowsAny<ReportException>(() => _host.Store.Get("Bad.xlsx", null));
    }

    [Fact]
    public async Task A_template_over_the_size_limit_is_refused_before_it_is_read()
    {
        await using var small = new ExcelHost(o => o.MaxTemplateBytes = 2_000);
        small.Write("Big.xlsx", Templates.Wide(30));

        var error = Assert.Throws<ReportLimitExceededException>(() => small.Store.Get("Big.xlsx", null));

        Assert.Equal("MaxTemplateBytes", error.Limit);
    }

    [Fact]
    public void Placeholder_problems_in_a_template_are_reported_when_it_is_loaded()
    {
        _host.Write("R.xlsx", Templates.Sheet(ws => ws.Cell("A1").Value = "{{bad name}}"));

        var error = Assert.Throws<ReportTemplateException>(() => _host.Store.Get("R.xlsx", null));

        Assert.Contains(error.Problems, p => p.Location == "S!A1");
    }

    [Fact]
    public void The_cache_is_bounded()
    {
        for (var i = 0; i < 140; i++) _host.Write($"R{i}.xlsx", Templates.Sheet(ws => ws.Cell("A1").Value = "x"));

        for (var i = 0; i < 140; i++) _host.Store.Get($"R{i}.xlsx", null);

        Assert.True(_host.Store.CachedTemplates <= 128);
    }
}
