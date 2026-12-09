using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AspNet.Core.ReportForge.DemoApp.Components;
using UglyToad.PdfPig;

namespace AspNet.Core.ReportForge.Gotenberg.Tests;

/// <summary>Skipped, visibly, unless REPORTFORGE_TEST_GOTENBERG names a server (see docker-compose.gotenberg.yml).</summary>
public sealed class GotenbergFactAttribute : FactAttribute
{
    public static readonly string? Server = Environment.GetEnvironmentVariable("REPORTFORGE_TEST_GOTENBERG");

    public GotenbergFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Server)) Skip = "REPORTFORGE_TEST_GOTENBERG is not set.";
    }
}

public sealed class ReportHost : IAsyncDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("reportforge-gotenberg-");
    private WebApplication _app = null!;

    public IReportEngine Engine => _app.Services.GetRequiredService<IReportEngine>();
    public IServiceProvider Services => _app.Services;
    public string Root => Path.Combine(_temp.FullName, "Reports");

    public void Write(string relativePath, string content)
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>A copy of the demo's reports, printed by Gotenberg or by the in-process Chromium.</summary>
    public static async Task<ReportHost> StartAsync(
        string? gotenberg, Action<ReportForgeOptions>? configure = null, Action<IReportForgeBuilder>? converter = null,
        bool scripts = false)
    {
        var host = new ReportHost();
        var source = Path.Combine(AppContext.BaseDirectory, "DemoReports");
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(host.Root, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ReportHost).Assembly.GetName().Name,
            ContentRootPath = host._temp.FullName,
        });
        builder.Logging.ClearProviders();
        var forge = builder.Services.AddReportForge(configure).AddRazorReport<MonthlySummaryReport>("Monthly/Summary.razor");
        if (converter is not null) converter(forge);
        else if (gotenberg is not null) forge.AddGotenbergPdfConverter(gotenberg, o => o.AllowJavaScript = scripts);
        else forge.AddPlaywrightPdfConverter();
        host._app = builder.Build();
        await Task.CompletedTask;
        return host;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _temp.Delete(recursive: true);
    }
}

internal static class Pdf
{
    /// <summary>Letters only: the two Chromium versions place spaces differently.</summary>
    public static string Text(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return string.Concat(document.GetPages().SelectMany(p => p.Letters).Select(l => l.Value))
            .Replace(" ", "").Replace(" ", "");
    }

    public static List<(int Width, int Height)> Pages(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return document.GetPages().Select(p => ((int)Math.Round(p.Width), (int)Math.Round(p.Height))).ToList();
    }

    public static string Raw(byte[] pdf) => System.Text.Encoding.Latin1.GetString(pdf);
}
