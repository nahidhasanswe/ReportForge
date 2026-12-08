namespace AspNet.Core.ReportForge.Tests;

public sealed class LinkedFolderTests : IAsyncLifetime
{
    private readonly ReportFixture _fixture = new();

    public Task InitializeAsync() => _fixture.InitializeAsync();
    public Task DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task A_change_in_a_linked_folder_inside_the_reports_is_noticed()
    {
        if (OperatingSystem.IsWindows()) return; // links need a privilege there
        _fixture.Write("Real/Linked.cshtml", "<p>before</p>");
        Directory.CreateSymbolicLink(Path.Combine(_fixture.Root, "Alias"), Path.Combine(_fixture.Root, "Real"));
        Assert.Contains("before", await _fixture.Engine.RenderHtmlAsync("Alias/Linked.cshtml", null));
        await Task.Delay(1500); // let the watcher settle

        _fixture.Write("Real/Linked.cshtml", "<p>after the change</p>");

        var html = "";
        for (var i = 0; i < 100 && !html.Contains("after"); i++)
        {
            await Task.Delay(100);
            html = await _fixture.Engine.RenderHtmlAsync("Alias/Linked.cshtml", null);
        }
        Assert.Contains("after the change", html);
    }

    [Fact]
    public async Task A_repeated_attribute_on_a_stylesheet_link_does_not_fail_the_render()
    {
        _fixture.Write("Twice.cshtml", "<link rel=\"stylesheet\" href=\"t.css\" href=\"other.css\"><p>x</p>");
        _fixture.Write("t.css", "p { color: red }");

        var html = await _fixture.Engine.RenderHtmlAsync("Twice.cshtml", null,
            new RenderOptions { InlineLocalAssets = true });

        Assert.Contains("color: red", html);
    }
}
