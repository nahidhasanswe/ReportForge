using Microsoft.Extensions.DependencyInjection;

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
    public async Task A_link_inside_a_linked_folder_is_watched_too_and_loops_end()
    {
        if (OperatingSystem.IsWindows()) return;
        _fixture.Write("Other/Deep.cshtml", "<p>before</p>");
        _fixture.Write("Real/keep.txt", "x");
        string At(string path) => Path.Combine(_fixture.Root, path);
        Directory.CreateSymbolicLink(At("Real/Sub"), At("Other"));
        Directory.CreateSymbolicLink(At("Alias"), At("Real"));
        Directory.CreateSymbolicLink(At("Other/Back"), At("Real"));   // a loop
        Directory.CreateSymbolicLink(At("Other/Up"), _fixture.Root);
        Assert.Contains("before", await _fixture.Engine.RenderHtmlAsync("Alias/Sub/Deep.cshtml", null));
        await Task.Delay(1500);

        _fixture.Write("Other/Deep.cshtml", "<p>after the change</p>");

        var html = "";
        for (var i = 0; i < 100 && !html.Contains("after"); i++)
        {
            await Task.Delay(100);
            html = await _fixture.Engine.RenderHtmlAsync("Alias/Sub/Deep.cshtml", null);
        }
        Assert.Contains("after the change", html);
    }

    [Fact]
    public async Task Many_links_to_each_other_cost_a_bounded_amount_of_scanning()
    {
        if (OperatingSystem.IsWindows()) return;
        string At(string path) => Path.Combine(_fixture.Root, path);
        const int folders = 8;
        for (var i = 0; i < folders; i++) _fixture.Write($"F{i}/R{i}.cshtml", "<p>r</p>");
        for (var i = 0; i < folders; i++)
            for (var j = 0; j < folders; j++)
                if (i != j) Directory.CreateSymbolicLink(At($"F{i}/L{j}"), At($"F{j}"));

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var files = AspNet.Core.ReportForge.Discovery.ReportDirectory.Scan(_fixture.Root, _ => true);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"{files.Count} entries took {clock.Elapsed}");
    }

    private sealed class Capture : Microsoft.Extensions.Logging.ILogger
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }

    [Fact]
    public void Many_links_to_one_folder_are_not_a_limit_but_many_folders_are_and_it_is_said_once()
    {
        if (OperatingSystem.IsWindows()) return;
        string At(string path) => Path.Combine(_fixture.Root, path);
        _fixture.Write("Shared/S.cshtml", "<p>s</p>");
        for (var i = 0; i < 250; i++) Directory.CreateSymbolicLink(At($"Alias{i}"), At("Shared"));
        var log = new Capture();

        var files = AspNet.Core.ReportForge.Discovery.ReportDirectory.Scan(_fixture.Root, _ => true, log);

        Assert.Contains("Alias249/S.cshtml", files.Keys);
        Assert.Empty(log.Warnings);

        for (var i = 0; i < 250; i++)
        {
            _fixture.Write($"Own{i}/O.cshtml", "<p>o</p>");
            Directory.CreateSymbolicLink(At($"Link{i}"), At($"Own{i}"));
        }
        AspNet.Core.ReportForge.Discovery.ReportDirectory.Scan(_fixture.Root, _ => true, log);
        AspNet.Core.ReportForge.Discovery.ReportDirectory.Scan(_fixture.Root, _ => true, log);

        // Each limit is said once, however often the folder is scanned.
        Assert.Equal(log.Warnings.Distinct().Count(), log.Warnings.Count);
        Assert.Contains(log.Warnings, w => w.Contains("different linked folders"));
    }

    [Fact]
    public async Task A_look_alike_of_the_tenant_folder_gives_no_assets()
    {
        _fixture.Write("_Tenants/acme/secret.css", "acme");
        var assets = _fixture.Services.GetRequiredService<IReportAssetProvider>();

        Assert.NotNull(assets.Find("secret.css", "acme"));
        Assert.Null(assets.Find("_Tenant\u017f/acme/secret.css", "other"));
        Assert.Null(assets.Find("_TENANTS/acme/secret.css"));
    }

    [Fact]
    public async Task A_name_written_in_the_other_unicode_form_is_found()
    {
        var decomposed = "R\u00e9sum\u00e9".Normalize(System.Text.NormalizationForm.FormD) + ".cshtml";
        _fixture.Write(decomposed, "<p>cv</p>");
        var composed = decomposed.Normalize(System.Text.NormalizationForm.FormC);
        if (!File.Exists(Path.Combine(_fixture.Root, composed))) return; // this file system keeps the forms apart

        Assert.Contains("cv", await _fixture.Engine.RenderHtmlAsync(composed, null));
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
