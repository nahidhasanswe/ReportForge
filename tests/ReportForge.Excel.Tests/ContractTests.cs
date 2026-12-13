namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class ContractTests
{
    [Theory]
    [InlineData(ReportFormat.Html, "text/html; charset=utf-8", ".html")]
    [InlineData(ReportFormat.Pdf, "application/pdf", ".pdf")]
    [InlineData(ReportFormat.Excel, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ".xlsx")]
    public void Every_format_has_a_content_type_and_extension(ReportFormat format, string contentType, string extension)
    {
        Assert.Equal(contentType, ReportFormats.ContentTypeOf(format));
        Assert.Equal(extension, ReportFormats.ExtensionOf(format));
    }

    [Fact]
    public void An_unknown_format_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ReportFormats.ContentTypeOf((ReportFormat)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReportFormats.ExtensionOf((ReportFormat)99));
    }

    [Fact]
    public void Excel_options_are_render_options_and_default_to_the_configured_time_limit()
    {
        var options = new ExcelRenderOptions { Tenant = "acme", JsonBinding = JsonModelBinding.Exact };

        RenderOptions asBase = options;
        Assert.Equal("acme", asBase.Tenant);
        Assert.Null(options.Timeout);
        Assert.Null(options.DocumentTitle);
    }

    [Fact]
    public void A_limit_error_names_the_limit_and_the_sizes_but_carries_no_data()
    {
        var error = new ReportLimitExceededException("MaxRows", 100_001, 100_000);

        Assert.Equal("MaxRows", error.Limit);
        Assert.Equal(100_001, error.Observed);
        Assert.Equal(100_000, error.Maximum);
        Assert.Contains("MaxRows", error.Message);
        Assert.IsAssignableFrom<ReportExcelException>(error);
        Assert.IsAssignableFrom<ReportException>(error);
    }

    [Fact]
    public void A_template_error_lists_every_problem_with_its_place()
    {
        var error = new ReportTemplateException([
            new ReportTemplateProblem("Summary!C7", "Unknown token '{{Foo|}}'."),
            new ReportTemplateProblem(null, "Macros are not allowed."),
        ]);

        Assert.Equal(2, error.Problems.Count);
        Assert.Contains("Summary!C7: Unknown token", error.Message);
        Assert.Contains("Macros are not allowed.", error.Message);
        Assert.Single(new ReportTemplateException("Not an xlsx file.").Problems);
    }

    [Fact]
    public void A_busy_error_is_a_report_error()
    {
        Assert.IsAssignableFrom<ReportException>(new ReportBusyException("No render slot was free."));
    }
}
