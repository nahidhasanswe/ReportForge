using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Excel.Tests;

/// <summary>An application with Excel reports and the studio mapped, on a loopback port.</summary>
internal sealed class StudioHost : IAsyncDisposable
{
    private sealed class HeaderAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Role", out var role)) return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "tester"), new Claim(ClaimTypes.Role, role.ToString())], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("reportforge-excel-studio-");
    private WebApplication _app = null!;

    public HttpClient Client { get; private set; } = null!;
    public string Url { get; private set; } = "";
    public string Root => Path.Combine(_temp.FullName, "Reports");
    public IExcelReportEngine Engine => _app.Services.GetRequiredService<IExcelReportEngine>();

    public static async Task<StudioHost> StartAsync(
        Action<ExcelReportOptions>? configure = null, bool requirePolicy = false, bool editing = false, string environment = "Development")
    {
        var host = new StudioHost();
        Directory.CreateDirectory(host.Root);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(StudioHost).Assembly.GetName().Name,
            ContentRootPath = host._temp.FullName,
            EnvironmentName = environment,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddReportForge(o => o.StudioAllowEditing = editing).AddExcelReports(configure);
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("Test", null);
        builder.Services.AddAuthorizationBuilder().AddPolicy("Admins", p => p.RequireRole("admin"));

        var app = host._app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        var studio = app.MapReportForgeStudio();
        if (requirePolicy) studio.RequireAuthorization("Admins");
        await app.StartAsync();

        var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        host.Url = url;
        host.Client = new HttpClient { BaseAddress = new Uri($"{url}/report-studio/") };
        return host;
    }

    public void WriteText(string relativePath, string text) => Write(relativePath, System.Text.Encoding.UTF8.GetBytes(text));

    public string Write(string relativePath, byte[] bytes)
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-1));
        return path;
    }

    public Task<HttpResponseMessage> PostAsync(string path, object body, bool header = true, string? origin = null, string? role = null, string? site = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (header) request.Headers.Add("X-ReportForge", "1");
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (site is not null) request.Headers.Add("Sec-Fetch-Site", site);
        if (role is not null) request.Headers.Add("X-Role", role);
        return Client.SendAsync(request);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try { _temp.Delete(recursive: true); return; }
            catch (IOException) { await Task.Delay(100); }
            catch (UnauthorizedAccessException) { await Task.Delay(100); }
        }
    }
}
