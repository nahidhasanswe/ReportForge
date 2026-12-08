using System.Collections;
using System.Reflection;
using AspNet.Core.ReportForge.Discovery;
using Microsoft.Extensions.DependencyInjection;

namespace AspNet.Core.ReportForge.Tests;

/// <summary>Names and tenant keys can come from a request, so made-up ones must not be remembered.</summary>
public sealed class UnknownNameTests : IAsyncLifetime
{
    private readonly ReportFixture _fixture = new();

    public Task InitializeAsync() => _fixture.InitializeAsync();
    public Task DisposeAsync() => _fixture.DisposeAsync();

    // Each cached compilation or lookup holds a watch on the files it depends on.
    private int Watched()
    {
        var watcher = _fixture.Services.GetRequiredService<ReportFileWatcher>();
        var field = typeof(ReportFileWatcher).GetField("_tokens", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return ((ICollection)field.GetValue(watcher)!).Count;
    }

    [Fact]
    public async Task Unknown_report_names_leave_nothing_behind()
    {
        await _fixture.Engine.RenderHtmlAsync("ByName.cshtml", null);
        var before = Watched();

        for (var i = 0; i < 50; i++)
        {
            await Assert.ThrowsAsync<ReportNotFoundException>(() => _fixture.Engine.RenderHtmlAsync($"nope{i}.cshtml", null));
            await Assert.ThrowsAsync<ReportNotFoundException>(() => _fixture.Engine.RenderHtmlAsync($"nope{i}/x.cshtml", null));
        }

        Assert.Equal(before, Watched());
    }

    [Fact]
    public async Task Unknown_tenant_keys_leave_nothing_behind()
    {
        await _fixture.Engine.RenderHtmlAsync("ByName.cshtml", null, options: new RenderOptions { Tenant = "first" });
        var before = Watched();

        for (var i = 0; i < 50; i++)
        {
            var html = await _fixture.Engine.RenderHtmlAsync("ByName.cshtml", null, options: new RenderOptions { Tenant = $"t{i}" });
            Assert.Contains("shared-stamp", html);
        }

        Assert.Equal(before, Watched());
    }

    [Fact]
    public async Task A_report_or_tenant_folder_added_later_is_found()
    {
        var options = new RenderOptions { Tenant = "late" };
        await Assert.ThrowsAsync<ReportNotFoundException>(() => _fixture.Engine.RenderHtmlAsync("Later.cshtml", null));
        await _fixture.Engine.RenderHtmlAsync("ByName.cshtml", null, options: options);

        _fixture.Write("Later.cshtml", "<p>now here</p>");
        _fixture.Write("_Tenants/late/_Partials/_Stamp.cshtml", "<i>late-stamp</i>");

        Assert.Contains("now here", await _fixture.Engine.RenderHtmlAsync("Later.cshtml", null));
        Assert.Contains("late-stamp", await _fixture.Engine.RenderHtmlAsync("ByName.cshtml", null, options: options));
    }
}
