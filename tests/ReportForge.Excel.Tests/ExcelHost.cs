using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AspNet.Core.ReportForge.Excel.Tests;

/// <summary>A throwaway reports directory and the real engine, built through the same registration an application uses.</summary>
internal sealed class ExcelHost : IAsyncDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("reportforge-excel-");
    private readonly WebApplication _app;

    public ExcelHost(Action<ExcelReportOptions>? configure = null, Action<IServiceCollection>? services = null, Action<IReportForgeBuilder>? reports = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ExcelHost).Assembly.GetName().Name,
            ContentRootPath = _temp.FullName,
        });
        builder.Logging.ClearProviders();
        services?.Invoke(builder.Services);
        var forge = builder.Services.AddReportForge().AddExcelReports(configure);
        reports?.Invoke(forge);
        Directory.CreateDirectory(Root);
        _app = builder.Build();
    }

    public string Root => Path.Combine(_temp.FullName, "Reports");
    public IServiceProvider Services => _app.Services;
    public IExcelReportEngine Engine => _app.Services.GetRequiredService<IExcelReportEngine>();
    internal TemplateStore Store => _app.Services.GetRequiredService<TemplateStore>();

    /// <summary>Writes a template, dated an hour ago so that the store treats it as settled and may keep it.</summary>
    public string Write(string relativePath, byte[] xlsx, bool settled = true)
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, xlsx);
        if (settled) File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-1));
        return path;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try { _temp.Delete(recursive: true); return; }
            catch (IOException) { await Task.Delay(100); }     // a file held for a moment, as on Windows
            catch (UnauthorizedAccessException) { await Task.Delay(100); }
        }
    }
}
