using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AspNet.Core.ReportForge.Testing;

namespace AspNet.Core.ReportForge.Tests;

public sealed class VerifierTests : IAsyncDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("reportforge-verify-");
    private WebApplication? _app;

    private void Write(string relativePath, string content)
    {
        var path = Path.Combine(_temp.FullName, "Reports", relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private Task<ReportVerificationResult> Verify(ReportVerifierOptions? options = null)
    {
        if (_app is null)
        {
            Directory.CreateDirectory(Path.Combine(_temp.FullName, "Reports"));
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ApplicationName = typeof(VerifierTests).Assembly.GetName().Name,
                ContentRootPath = _temp.FullName,
            });
            builder.Logging.ClearProviders();
            builder.Services.AddReportForge(o => o.InlineLocalAssets = true);
            _app = builder.Build();
        }
        return ReportVerifier.VerifyAsync(_app.Services, options);
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
        _temp.Delete(recursive: true);
    }

    [Fact]
    public async Task A_file_of_a_type_that_is_not_served_fails_and_is_not_called_missing()
    {
        Write("Pic.cshtml", "<img src=\"logo.bmp\">");
        Write("Pic.sample.json", "{}");
        Write("logo.bmp", "bmp");

        var result = await Verify();

        Assert.False(result.Succeeded);
        Assert.Empty(result.Reports[0].MissingAssets);
        Assert.Equal(["logo.bmp"], result.Reports[0].UnservedAssets);
        Assert.Contains("logo.bmp", result.ToString());
    }

    [Fact]
    public async Task A_sprite_file_that_is_missing_is_reported()
    {
        Write("Icons.cshtml", "<svg><use href=\"icons.svg#a\"/><use href=\"#local\"/></svg>");
        Write("Icons.sample.json", "{}");

        var result = await Verify();

        Assert.False(result.Succeeded);
        Assert.Equal(["icons.svg"], result.Reports[0].MissingAssets);
    }

    [Fact]
    public async Task A_tenants_own_file_of_such_a_type_is_not_called_missing_either()
    {
        Write("Pic.cshtml", "<img src=\"only.bmp\">");
        Write("Pic.sample.json", "{}");
        Write("_Tenants/acme/only.bmp", "bmp");

        var result = await Verify(new ReportVerifierOptions { Tenants = { "acme" } });

        var tenant = result.Reports.Single(r => r.Tenant == "acme");
        Assert.Equal(["only.bmp"], tenant.UnservedAssets);
        Assert.Empty(tenant.MissingAssets);
    }

    [Fact]
    public async Task No_reports_is_a_failure_not_a_pass()
    {
        var result = await Verify();

        Assert.False(result.Succeeded);
        Assert.Contains("No reports", Assert.Throws<ReportVerificationException>(result.EnsureSucceeded).Message);
    }

    [Fact]
    public async Task Each_problem_is_named()
    {
        Write("Good/Good.cshtml", """<link rel="stylesheet" href="Good.css"><img src="https://elsewhere.test/a.png"><p>@Model.Name</p>""");
        Write("Good/Good.css", "p { color: red }");
        Write("Good/Good.sample.json", """{ "Name": "x" }""");
        Write("WrongData.cshtml", "<p>@Model.Name</p>");
        Write("WrongData.sample.json", """{ "name": "case matters" }""");
        Write("Broken.cshtml", "<p>@(1 +)</p>");
        Write("Broken.sample.json", "{}");
        Write("Lost.cshtml", """<link rel="stylesheet" href="Lost.css"><img src="/_Assets/gone.png"><script src="gone.js"></script>""");
        Write("Lost.sample.json", "{}");
        Write("NoData.cshtml", "<p>x</p>");

        var result = await Verify();
        var checks = result.Reports.ToDictionary(r => r.ReportPath);

        Assert.True(checks["Good/Good.cshtml"].Succeeded, result.ToString());
        Assert.Contains("Name", checks["WrongData.cshtml"].Error);
        Assert.NotNull(checks["Broken.cshtml"].Error);
        Assert.Equal(["Lost.css", "_Assets/gone.png", "gone.js"], checks["Lost.cshtml"].MissingAssets);
        Assert.Contains("no sample data", checks["NoData.cshtml"].Error);
        var message = Assert.Throws<ReportVerificationException>(result.EnsureSucceeded).Message;
        Assert.StartsWith("1 of 5", message);
        Assert.Contains("missing Lost.css", message);
    }

    [Fact]
    public async Task Missing_data_can_be_allowed_and_tenants_are_checked_too()
    {
        Write("A.cshtml", "<p>shared</p>");
        Write("A.sample.json", "{}");
        Write("_Tenants/acme/A.cshtml", """<img src="only-acme-lacks.png">""");
        Write("B.cshtml", "<p>b</p>");

        var options = new ReportVerifierOptions { RequireSampleData = false };
        options.Tenants.Add("acme");
        var result = await Verify(options);

        Assert.True(result.Reports.Single(r => r.ReportPath == "A.cshtml" && r.Tenant is null).Succeeded);
        Assert.False(result.Reports.Single(r => r.ReportPath == "A.cshtml" && r.Tenant == "acme").Succeeded);
        Assert.All(result.Reports.Where(r => r.ReportPath == "B.cshtml"), r => Assert.True(r.Skipped && r.Succeeded));
        Assert.Contains("2 skipped", result.ToString());
        Assert.DoesNotContain("4 of 4", result.ToString());
    }

    [Fact]
    public async Task A_run_where_nothing_was_rendered_is_not_a_pass()
    {
        Write("B.cshtml", "<p>b</p>");
        Write("C.cshtml", "<p>c</p>");

        var result = await Verify(new ReportVerifierOptions { RequireSampleData = false });

        Assert.All(result.Reports, r => Assert.True(r.Skipped));
        Assert.False(result.Succeeded);
        var message = Assert.Throws<ReportVerificationException>(result.EnsureSucceeded).Message;
        Assert.Contains("No report was rendered", message);
        Assert.DoesNotContain("2 of 2", message);
        Assert.Contains("2 skipped", message);
    }

    [Fact]
    public async Task Skipped_reports_are_counted_apart_from_passes()
    {
        Write("A.cshtml", "<p>a</p>");
        Write("A.sample.json", "{}");
        Write("B.cshtml", "<p>b</p>");

        var result = await Verify(new ReportVerifierOptions { RequireSampleData = false });

        Assert.True(result.Succeeded);
        Assert.StartsWith("1 of 2 report checks passed, 1 skipped", result.ToString());
    }

    [Fact]
    public async Task The_example_in_the_assistant_guide_really_works()
    {
        var guide = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "SKILL.md"));
        var examples = Regex.Matches(guide, @"`Reports/(?<path>[^`]+)`\s*\n```\w+\n(?<code>.*?)\n```", RegexOptions.Singleline);
        Assert.Equal(3, examples.Count);
        foreach (Match example in examples) Write(example.Groups["path"].Value, example.Groups["code"].Value);

        var result = await Verify();

        result.EnsureSucceeded();
        Assert.Equal("Order/Order.cshtml", Assert.Single(result.Reports).ReportPath);
    }
}
