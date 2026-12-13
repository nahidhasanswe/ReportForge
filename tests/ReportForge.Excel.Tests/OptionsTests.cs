using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class OptionsTests
{
    private static readonly ExcelReportOptionsValidator Validator = new();

    private static string[] Failures(Action<ExcelReportOptions> change)
    {
        var options = new ExcelReportOptions();
        change(options);
        var result = Validator.Validate(null, options);
        return result.Failed ? result.Failures!.ToArray() : [];
    }

    [Fact]
    public void The_defaults_are_valid_and_safe()
    {
        var options = new ExcelReportOptions();

        Assert.True(Validator.Validate(null, options).Succeeded);
        Assert.Equal(100_000, options.MaxRows);
        Assert.Equal(1_500_000, options.MaxCells);
        Assert.Equal(DecimalPolicy.NumberOrText, options.DecimalPolicy);
        Assert.Equal(DateTimeOffsetPolicy.PreserveWallClock, options.DateTimeOffsetPolicy);
        Assert.Equal(FormulaInjectionPolicy.TreatAsText, options.FormulaInjection);
        Assert.False(options.EvaluateFormulasOnSave);
        Assert.InRange(options.MaxConcurrentRenders, 1, Environment.ProcessorCount);
    }

    public static TheoryData<string, Action<ExcelReportOptions>> Invalid => new()
    {
        { "MaxConcurrentRenders", o => o.MaxConcurrentRenders = 0 },
        { "MaxConcurrentRenders", o => o.MaxConcurrentRenders = 257 },
        { "RenderTimeout", o => o.RenderTimeout = TimeSpan.Zero },
        { "RenderTimeout", o => o.RenderTimeout = TimeSpan.FromHours(1) },
        { "QueueWaitTimeout", o => o.QueueWaitTimeout = TimeSpan.FromSeconds(-1) },
        { "MaxRows", o => o.MaxRows = 0 },
        { "MaxRows", o => o.MaxRows = 1_048_576 },
        { "MaxCells", o => o.MaxCells = o.MaxRows - 1 },
        { "MaxCells", o => o.MaxCells = 200_000_000 },
        { "MaxSheets", o => o.MaxSheets = 0 },
        { "MaxOutputBytes", o => o.MaxOutputBytes = 0 },
        { "MaxTemplateBytes", o => o.MaxTemplateBytes = -1 },
        { "MaxTemplateUncompressedBytes", o => o.MaxTemplateUncompressedBytes = o.MaxTemplateBytes - 1 },
        { "MaxTemplateEntries", o => o.MaxTemplateEntries = 0 },
        { "MaxTemplateCompressionRatio", o => o.MaxTemplateCompressionRatio = 1 },
        { "MaxJsonBytes", o => o.MaxJsonBytes = 0 },
        { "MaxJsonDepth", o => o.MaxJsonDepth = 0 },
        { "MemoryLoadRejectThreshold", o => o.MemoryLoadRejectThreshold = 1.5 },
        { "MemoryLoadRejectThreshold", o => o.MemoryLoadRejectThreshold = double.NaN },
        { "DecimalPolicy", o => o.DecimalPolicy = (DecimalPolicy)99 },
        { "DateTimeOffsetPolicy", o => o.DateTimeOffsetPolicy = (DateTimeOffsetPolicy)99 },
        { "FormulaInjection", o => o.FormulaInjection = (FormulaInjectionPolicy)99 },
        { "StudioPreviewRows", o => o.StudioPreviewRows = 0 },
        { "StudioPreviewItems", o => o.StudioPreviewItems = 5_001 },
        { "StudioPreviewMaxBytes", o => o.StudioPreviewMaxBytes = 1024 },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void A_setting_that_cannot_work_is_named_in_the_error(string setting, Action<ExcelReportOptions> change)
    {
        var failures = Failures(change);

        Assert.Contains(failures, f => f.Contains(setting));
    }

    [Fact]
    public void Every_problem_is_reported_at_once()
    {
        var failures = Failures(o => { o.MaxRows = 0; o.MaxSheets = 0; o.RenderTimeout = TimeSpan.Zero; });

        Assert.True(failures.Length >= 3);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1_048_575)]
    public void The_largest_and_smallest_row_limits_are_allowed(int rows)
    {
        Assert.Empty(Failures(o => { o.MaxRows = rows; o.MaxCells = Math.Max(o.MaxCells, rows); }));
    }

    private static WebApplication Build(Action<ExcelReportOptions>? configure, int times = 1)
    {
        var root = Directory.CreateTempSubdirectory("reportforge-excel-options-");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(OptionsTests).Assembly.GetName().Name,
            ContentRootPath = root.FullName,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var reportForge = builder.Services.AddReportForge();
        for (var i = 0; i < times; i++) reportForge.AddExcelReports(configure);
        return builder.Build();
    }

    [Fact]
    public async Task Settings_given_to_AddExcelReports_are_used()
    {
        await using var app = Build(o => { o.MaxRows = 5; o.DecimalPolicy = DecimalPolicy.Throw; });
        await app.StartAsync();

        var options = app.Services.GetRequiredService<IOptions<ExcelReportOptions>>().Value;
        Assert.Equal(5, options.MaxRows);
        Assert.Equal(DecimalPolicy.Throw, options.DecimalPolicy);
    }

    [Fact]
    public async Task Calling_AddExcelReports_twice_adds_to_the_same_settings_and_one_validator()
    {
        await using var app = Build(o => o.MaxSheets += 1, times: 2);
        await app.StartAsync();

        // Both calls' settings are applied, to the one set of options.
        Assert.Equal(52, app.Services.GetRequiredService<IOptions<ExcelReportOptions>>().Value.MaxSheets);
        Assert.Single(app.Services.GetServices<IValidateOptions<ExcelReportOptions>>()
            .OfType<ExcelReportOptionsValidator>());
    }

    [Fact]
    public async Task A_setting_that_cannot_work_stops_the_host_when_it_starts()
    {
        await using var app = Build(o => o.MaxRows = 0);

        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => app.StartAsync());
        Assert.Contains("MaxRows", error.Message);
    }
}
