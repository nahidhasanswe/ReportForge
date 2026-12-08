using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace AspNet.Core.ReportForge.IntegrationTests;

public sealed class StudioComponentSourceTests : IAsyncLifetime
{
    private StudioHost _host = null!;

    public async Task InitializeAsync() => _host = await StudioHost.StartAsync(editing: true, componentsDirectory: "Components");
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private Task<HttpResponseMessage> Get(string path) => _host.Client.GetAsync("api/file?path=" + Uri.EscapeDataString(path));

    private Task<HttpResponseMessage> Save(string path, string content, string? version) =>
        _host.PostAsync("api/file", new { path, content, version });

    [Fact]
    public async Task Component_sources_are_listed_and_matched_to_their_reports()
    {
        var files = await _host.Client.GetFromJsonAsync<string[]>("api/files");
        var components = await _host.Client.GetFromJsonAsync<JsonElement>("api/components");

        Assert.Equal(["~components/Card.razor", "~components/Shared/Badge.razor"],
            files!.Where(f => f.StartsWith('~')));
        Assert.Equal("~components/Card.razor",
            components.GetProperty("sources").GetProperty("Cards/Card.razor").GetString());
    }

    [Fact]
    public async Task A_component_source_can_be_read_saved_and_created()
    {
        var file = await (await Get("~components/Card.razor")).Content.ReadFromJsonAsync<JsonElement>();

        var saved = await Save("~components/Card.razor", "<h1>Changed</h1>\n", file.GetProperty("version").GetString());
        var stale = await Save("~components/Card.razor", "x", file.GetProperty("version").GetString());
        var created = await _host.PostAsync("api/file/new", new { path = "~components/Shared/Footer.razor" });

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("<h1>Changed</h1>\n", File.ReadAllText(_host.SourcePath("Card.razor")));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.Contains("@code", File.ReadAllText(_host.SourcePath("Shared/Footer.razor")));
    }

    [Fact]
    public async Task The_studio_page_gives_dotnet_watch_nowhere_to_inject_its_reload_script()
    {
        var page = await _host.Client.GetStringAsync("");

        Assert.Contains("</script>", page);
        Assert.DoesNotContain("</body>", page, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("~components/../Reports/Plain.cshtml")]
    [InlineData("~components/../outside.razor")]
    [InlineData("~components//etc/x.razor")]
    [InlineData("~components/Notes.cs")]
    [InlineData("~components/Card.cshtml")]
    [InlineData("~components/obj/Generated.razor")]
    [InlineData("~components/bin/x.razor")]
    [InlineData("~components/.hidden.razor")]
    [InlineData("~other/Card.razor")]
    [InlineData("Plain.razor")]
    public async Task Nothing_else_can_be_reached(string path)
    {
        var read = await Get(path);
        var save = await Save(path, "x", null);
        var create = await _host.PostAsync("api/file/new", new { path });

        Assert.All([read, save, create], r => Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode));
        Assert.False(File.Exists(_host.SourcePath("../outside.razor")));
        Assert.Equal("build output", File.ReadAllText(_host.SourcePath("obj/Generated.razor")));
    }

    [Fact]
    public async Task Without_a_components_folder_no_source_is_reachable()
    {
        await using var host = await StudioHost.StartAsync(editing: true);
        host.WriteSource("Card.razor", "<h1>Card</h1>");

        var read = await host.Client.GetAsync("api/file?path=~components/Card.razor");
        var files = await host.Client.GetFromJsonAsync<string[]>("api/files");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, read.StatusCode);
        Assert.DoesNotContain(files!, f => f.StartsWith('~'));
    }

    [Theory]
    [InlineData("Development", false, false)]
    [InlineData("Production", true, true)]
    public async Task Source_editing_follows_the_editor_switch(string environment, bool editing, bool policy)
    {
        await using var host = await StudioHost.StartAsync(environment, requirePolicy: policy, editing: editing,
            componentsDirectory: "Components");
        host.Client.DefaultRequestHeaders.Add("X-Role", "admin");

        var responses = new[]
        {
            await host.Client.GetAsync("api/components"),
            await host.Client.GetAsync("api/file?path=~components/Card.razor"),
            await host.PostAsync("api/file", new { path = "~components/Card.razor", content = "x", version = (string?)null }),
        };

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
        Assert.Equal("<h1>Card</h1>\n", File.ReadAllText(host.SourcePath("Card.razor")));
    }
}
