using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using UglyToad.PdfPig;

namespace AspNet.Core.ReportForge.IntegrationTests;

/// <summary>A throwaway reports directory plus a real host and a real Chromium.</summary>
public sealed class PdfHost : IAsyncDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("reportforge-pdf-");
    private readonly LogCollector _logs = new();
    private readonly WebApplication _app;

    public PdfHost(Action<ReportForgeOptions>? configure = null)
    {
        Directory.CreateDirectory(Root);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(PdfHost).Assembly.GetName().Name,
            ContentRootPath = _temp.FullName
        });
        builder.Logging.ClearProviders().AddProvider(_logs);
        builder.Services.AddReportForge(options =>
        {
            // The 30 s default is for production. A shared CI runner can need longer to start Chromium and print;
            // a test that checks the timeout sets its own below.
            options.PdfTimeout = TimeSpan.FromSeconds(120);
            configure?.Invoke(options);
        }).AddPlaywrightPdfConverter();
        _app = builder.Build();
    }

    public string Root => Path.Combine(_temp.FullName, "Reports");
    public IReportEngine Engine => _app.Services.GetRequiredService<IReportEngine>();
    public IServiceProvider Services => _app.Services;
    public IReadOnlyCollection<string> Logs => _logs.Messages;

    public void Write(string relativePath, string content)
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        // Windows can keep a just-closed file locked for a moment; the folder is only scratch space.
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                _temp.Delete(recursive: true);
                return;
            }
            catch (IOException) when (attempt < 9)
            {
                await Task.Delay(100);
            }
            catch (IOException)
            {
                return;
            }
        }
    }

    private sealed class LogCollector : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        // Only the library's own messages: the framework warns about unrelated things, e.g. in containers.
        public ILogger CreateLogger(string categoryName) =>
            categoryName.StartsWith("AspNet.Core.ReportForge.", StringComparison.Ordinal) ? this : NullLogger.Instance;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format)
        {
            if (IsEnabled(level)) Messages.Enqueue(format(state, ex));
        }
        public void Dispose() { }
    }
}

public sealed record PdfPageInfo(int Width, int Height, string Text, int Images, string[] Fonts);

public static class Pdf
{
    /// <summary>Page sizes in whole points, plus each page's text without spaces.</summary>
    public static List<PdfPageInfo> Read(byte[] bytes)
    {
        using var document = PdfDocument.Open(bytes);
        return document.GetPages().Select(p => new PdfPageInfo(
            (int)Math.Round(p.Width), (int)Math.Round(p.Height),
            string.Concat(p.Letters.Select(l => l.Value)).Replace(" ", ""),
            p.GetImages().Count(),
            p.Letters.Select(l => l.FontName ?? "").Distinct().ToArray())).ToList();
    }
}

internal sealed class SizeComparer : IEqualityComparer<(int, int)>
{
    public static readonly SizeComparer Instance = new();
    // Chromium rounds page sizes to its own units.
    public bool Equals((int, int) x, (int, int) y) => Math.Abs(x.Item1 - y.Item1) <= 1 && Math.Abs(x.Item2 - y.Item2) <= 1;
    public int GetHashCode((int, int) size) => 0;
}
