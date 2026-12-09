using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AspNet.Core.ReportForge.Authentication.StudioTests;

/// <summary>The real studio, guarded by the Studio policy: the page loads signed out, its API does not.</summary>
public sealed class StudioShellTests
{
    private static async Task<(WebApplication App, string Url)> StartAsync(bool withPolicy)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var reports = Directory.CreateTempSubdirectory("rf-reports").FullName;
        builder.Services.AddReportForge(o => o.ReportsDirectory = reports);
        builder.Services.AddReportForgeAuthentication().AddCookie(o => o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest);
        builder.Services.AddAuthorizationBuilder().AddPolicy(ReportForgePolicies.Studio, p =>
            p.AddAuthenticationSchemes(ReportForgeSchemes.Cookie).RequireAuthenticatedUser());
        var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        var studio = app.MapReportForgeStudio();
        if (withPolicy) studio.RequireAuthorization(ReportForgePolicies.Studio);
        await app.StartAsync();
        return (app, app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
    }

    [Fact]
    public async Task Page_loads_signed_out_but_api_answers_401()
    {
        var (app, url) = await StartAsync(withPolicy: true);
        await using var _ = app;
        using var client = new HttpClient { BaseAddress = new Uri(url) };
        var page = await client.GetAsync("/report-studio/");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("<html", await page.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/report-studio/api/reports")).StatusCode);
    }

    [Fact]
    public async Task Without_a_policy_outside_development_the_page_is_still_refused()
    {
        var (app, url) = await StartAsync(withPolicy: false);
        await using var _ = app;
        using var client = new HttpClient { BaseAddress = new Uri(url) };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/report-studio/")).StatusCode);
    }
}
