using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AspNet.Core.ReportForge.Preview;

namespace AspNet.Core.ReportForge.IntegrationTests;

public sealed class StudioEditingTests : IAsyncLifetime
{
    private StudioHost _host = null!;

    public async Task InitializeAsync() => _host = await StudioHost.StartAsync(editing: true);
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private string FullPath(string relative) => Path.Combine(_host.Root, relative);

    private async Task<JsonElement> Read(string path) =>
        await _host.Client.GetFromJsonAsync<JsonElement>("api/file?path=" + Uri.EscapeDataString(path));

    private async Task<string> VersionOf(string path) => (await Read(path)).GetProperty("version").GetString()!;

    private Task<HttpResponseMessage> Save(string path, string content, string? version) =>
        _host.PostAsync("api/file", new { path, content, version });

    [Fact]
    public async Task Lists_templates_and_stylesheets_including_layouts()
    {
        _host.Write(".hidden/x.cshtml", "x");

        var files = await _host.Client.GetFromJsonAsync<string[]>("api/files");

        Assert.Equal(["Plain.cshtml", "Sales/Order.cshtml", "_Assets/base.css", "_Layouts/_Hidden.cshtml"], files!);
    }

    [Fact]
    public async Task Saving_changes_the_file_and_the_next_render()
    {
        var response = await Save("Plain.cshtml", "<p>changed</p>", await VersionOf("Plain.cshtml"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("<p>changed</p>", File.ReadAllText(FullPath("Plain.cshtml")));
        var html = "";
        for (var i = 0; i < 50 && !html.Contains("changed"); i++, await Task.Delay(100))
            html = await (await _host.PostAsync("api/render", new { report = "Plain.cshtml" })).Content.ReadAsStringAsync();
        Assert.Contains("changed", html);
        Assert.Empty(Directory.GetFiles(_host.Root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_change_made_elsewhere_is_not_overwritten()
    {
        var stale = await VersionOf("Plain.cshtml");
        _host.Write("Plain.cshtml", "<p>from the IDE</p>");

        var refused = await Save("Plain.cshtml", "<p>mine</p>", stale);
        var current = (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetString();

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("<p>from the IDE</p>", File.ReadAllText(FullPath("Plain.cshtml")));
        Assert.Equal(HttpStatusCode.OK, (await Save("Plain.cshtml", "<p>mine</p>", current)).StatusCode);
    }

    [Fact]
    public async Task A_deleted_file_is_only_recreated_on_purpose()
    {
        var version = await VersionOf("Plain.cshtml");
        File.Delete(FullPath("Plain.cshtml"));

        Assert.Equal(HttpStatusCode.Conflict, (await Save("Plain.cshtml", "x", version)).StatusCode);
        Assert.False(File.Exists(FullPath("Plain.cshtml")));
        Assert.Equal(HttpStatusCode.OK, (await Save("Plain.cshtml", "x", null)).StatusCode);
    }

    [Theory]
    [InlineData(true, "\r\n")]
    [InlineData(false, "\n")]
    public async Task Byte_order_mark_and_line_endings_are_kept(bool bom, string newLine)
    {
        var encoding = new UTF8Encoding(bom);
        File.WriteAllText(FullPath("Plain.cshtml"), $"one{newLine}two{newLine}", encoding);
        var file = await Read("Plain.cshtml");
        var otherNewLine = newLine == "\n" ? "\r\n" : "\n";

        await Save("Plain.cshtml", $"one{otherNewLine}three{otherNewLine}", file.GetProperty("version").GetString());

        Assert.False(file.GetProperty("content").GetString()!.StartsWith('﻿'));
        Assert.Equal([.. encoding.GetPreamble(), .. encoding.GetBytes($"one{newLine}three{newLine}")],
            File.ReadAllBytes(FullPath("Plain.cshtml")));
    }

    [Fact]
    public async Task Files_that_are_not_utf8_are_not_opened()
    {
        File.WriteAllBytes(FullPath("Latin.css"), [0x2F, 0x2A, 0xE9, 0x2A, 0x2F]);

        var response = await _host.Client.GetAsync("api/file?path=Latin.css");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task New_files_get_a_starter_and_never_replace_existing_ones()
    {
        var created = await _host.PostAsync("api/file/new", new { path = "Hr/Letter.cshtml" });
        var again = await _host.PostAsync("api/file/new", new { path = "Hr/Letter.cshtml" });
        var render = await _host.PostAsync("api/render", new { report = "Hr/Letter.cshtml" });

        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("New report", await render.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("../outside.cshtml")]
    [InlineData("..\\outside.cshtml")]
    [InlineData("/etc/x.cshtml")]
    [InlineData("a.js")]
    [InlineData("appsettings.json")]
    [InlineData("Sales/Order.sample.json")]
    [InlineData(".env.cshtml")]
    [InlineData(".git/x.cshtml")]
    [InlineData("bad|name.cshtml")]
    [InlineData("CON.cshtml")]
    [InlineData("nul.css")]
    [InlineData("Aux.old.cshtml")]
    [InlineData("com1.cshtml")]
    [InlineData("LPT9.cshtml")]
    [InlineData("Sales/prn.cshtml")]
    [InlineData("con/x.cshtml")]
    public async Task Disallowed_paths_are_refused(string path)
    {
        var read = await _host.Client.GetAsync("api/file?path=" + Uri.EscapeDataString(path));
        var save = await Save(path, "x", null);
        var create = await _host.PostAsync("api/file/new", new { path });

        Assert.All([read, save, create], r => Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode));
        Assert.False(File.Exists(Path.Combine(_host.Root, "..", "outside.cshtml")));
    }

    [Fact]
    public async Task Linked_files_and_folders_cannot_be_written_through()
    {
        if (OperatingSystem.IsWindows()) return;
        var outside = Directory.CreateTempSubdirectory("reportforge-outside-");
        try
        {
            var target = Path.Combine(outside.FullName, "t.cshtml");
            File.WriteAllText(target, "untouched");
            File.CreateSymbolicLink(FullPath("Link.cshtml"), target);
            Directory.CreateSymbolicLink(FullPath("LinkedFolder"), outside.FullName);

            var viaFile = await Save("Link.cshtml", "x", null);
            var viaFolder = await _host.PostAsync("api/file/new", new { path = "LinkedFolder/new.cshtml" });

            Assert.All([viaFile, viaFolder], r => Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode));
            Assert.Equal("untouched", File.ReadAllText(target));
            Assert.Single(outside.GetFiles());
        }
        finally
        {
            outside.Delete(recursive: true);
        }
    }

    // Links that stay inside the reports directory are legitimate for the host application, so only the studio's
    // own rule stops writing through them.
    [Theory]
    [InlineData("Link.cshtml", "Link.cshtml")]
    [InlineData("LinkedFolder/Existing.cshtml", "LinkedFolder/new.cshtml")]
    [InlineData("Dangling.cshtml", "Dangling.cshtml")]
    public async Task No_link_along_the_path_is_followed_by_save_or_create(string save, string create)
    {
        if (OperatingSystem.IsWindows()) return;
        _host.Write("Real/Existing.cshtml", "untouched");
        File.CreateSymbolicLink(FullPath("Link.cshtml"), FullPath("Real/Existing.cshtml"));
        Directory.CreateSymbolicLink(FullPath("LinkedFolder"), FullPath("Real"));
        File.CreateSymbolicLink(FullPath("Dangling.cshtml"), FullPath("Real/Missing.cshtml"));
        var version = StudioFileService.VersionOf(File.ReadAllBytes(FullPath("Real/Existing.cshtml")));

        var saved = await Save(save, "x", null);
        var savedWithVersion = await Save(save, "x", version);
        var created = await _host.PostAsync("api/file/new", new { path = create });

        Assert.All([saved, savedWithVersion, created], r => Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode));
        Assert.Equal("untouched", File.ReadAllText(FullPath("Real/Existing.cshtml")));
        Assert.Equal(["Existing.cshtml"], Directory.GetFiles(FullPath("Real")).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_save_replaces_the_file_in_one_step()
    {
        if (OperatingSystem.IsWindows()) return;
        var path = FullPath("Plain.cshtml");
        var version = await VersionOf("Plain.cshtml");
        var big = "<p>" + new string('x', 500_000) + "</p>";
        // An open handle follows the old file. Written in place, the file would be cut short or changed under it.
        await using var open = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        var response = await Save("Plain.cshtml", big, version);
        var seen = await new StreamReader(open).ReadToEndAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("<p>plain</p>", seen);
        Assert.Equal(big, File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(_host.Root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task The_bundled_editor_is_revalidated_by_version_not_cached_for_a_day()
    {
        using var first = await _host.Client.GetAsync("editor/vs/loader.js");
        var tag = first.Headers.ETag;
        var again = new HttpRequestMessage(HttpMethod.Get, "editor/vs/loader.js");
        again.Headers.IfNoneMatch.Add(tag ?? new("\"none\""));
        using var second = await _host.Client.SendAsync(again);

        Assert.NotNull(tag);
        Assert.DoesNotContain("max-age=86400", first.Headers.CacheControl?.ToString());
        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
    }

    [Fact]
    public async Task A_file_in_a_format_the_save_cannot_keep_is_refused()
    {
        var path = FullPath("Plain.cshtml");
        var utf32 = new byte[] { 0xFF, 0xFE, 0, 0, (byte)'a', 0, 0, 0, 0x0A, 0, 0, 0 };
        File.WriteAllBytes(path, utf32);

        var response = await Save("Plain.cshtml", "<p>new</p>", StudioFileService.VersionOf(utf32));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(utf32, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Writes_need_the_same_site_checks()
    {
        var body = new { path = "x.cshtml" };

        var noHeader = await _host.PostAsync("api/file/new", body, header: false);
        var foreign = await _host.PostAsync("api/file/new", body, origin: "https://evil.example");

        Assert.All([noHeader, foreign], r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
        Assert.False(File.Exists(FullPath("x.cshtml")));
    }

    [Fact]
    public async Task The_bundled_editor_is_served_compressed_or_not()
    {
        var plain = await _host.Client.GetStringAsync("editor/vs/loader.js");
        var request = new HttpRequestMessage(HttpMethod.Get, "editor/vs/editor/editor.main.js");
        request.Headers.Add("Accept-Encoding", "gzip");
        var compressed = await _host.Client.SendAsync(request);

        Assert.Contains("define", plain);
        Assert.Equal("gzip", compressed.Content.Headers.ContentEncoding.Single());
        Assert.Equal(HttpStatusCode.NotFound, (await _host.Client.GetAsync("editor/vs/nope.js")).StatusCode);
    }

    [Theory]
    [InlineData("Development", false, false)]
    [InlineData("Production", true, true)]
    [InlineData("Staging", true, true)]
    public async Task Editing_is_off_unless_enabled_and_in_development(string environment, bool enabled, bool policy)
    {
        await using var host = await StudioHost.StartAsync(environment, requirePolicy: policy, editing: enabled);
        host.Client.DefaultRequestHeaders.Add("X-Role", "admin");

        var responses = new[]
        {
            await host.Client.GetAsync("api/files"),
            await host.Client.GetAsync("api/file?path=Plain.cshtml"),
            await host.PostAsync("api/file", new { path = "Plain.cshtml", content = "x", version = (string?)null }),
            await host.PostAsync("api/file/new", new { path = "x.cshtml" }),
            await host.Client.GetAsync("editor/vs/loader.js"),
        };

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
        Assert.Contains("content=\"false\"", await host.Client.GetStringAsync(""));
        Assert.False(File.Exists(Path.Combine(host.Root, "x.cshtml")));
    }
}
