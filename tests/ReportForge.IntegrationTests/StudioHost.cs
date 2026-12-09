using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.IntegrationTests;

/// <summary>An application with the studio mapped, listening on a loopback port.</summary>
public sealed class StudioHost : IAsyncDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("reportforge-studio-");
    private WebApplication _app = null!;

    /// <summary>What the application logged, as "Level: message".</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> Logs { get; } = new();

    public HttpClient Client { get; private set; } = null!;
    public string Url { get; private set; } = "";
    public string Root => Path.Combine(_temp.FullName, "Reports");

    public static async Task<StudioHost> StartAsync(
        string environment = "Development", bool requirePolicy = false, string? pathBase = null, bool editing = false,
        string? componentsDirectory = null, bool remoteAccess = false, string? hostName = null, bool permissiveCors = false)
    {
        var host = new StudioHost();
        host.Write("_Assets/base.css", "body { background: url(/_Assets/dot.svg) } h1 { color: rgb(0, 90, 160) }");
        host.Write("_Assets/dot.svg", "<svg xmlns='http://www.w3.org/2000/svg' width='4' height='4'/>");
        host.Write("Sales/Order.cshtml", """
            <!DOCTYPE html><html><head><link rel="stylesheet" href="/_Assets/base.css"></head>
            <body><h1>Order @Model.number</h1><img src="/_Assets/dot.svg"><a href="//example.com/x">x</a></body></html>
            """);
        host.Write("Sales/Order.sample.json", """{ "number": "A-1" }""");
        host.Write("Plain.cshtml", "<p>plain</p>");
        host.Write("_Layouts/_Hidden.cshtml", "hidden");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(StudioHost).Assembly.GetName().Name,
            ContentRootPath = host._temp.FullName,
            EnvironmentName = environment,
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new CaptureProvider(host.Logs));
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var reportForge = builder.Services.AddReportForge(o =>
        {
            o.StudioAllowEditing = editing;
            o.StudioComponentsDirectory = componentsDirectory;
            o.StudioAllowRemoteAccess = remoteAccess;
            if (hostName is not null) o.StudioHostNames.Add(hostName);
        }).AddPlaywrightPdfConverter();
        if (componentsDirectory is not null)
        {
            // Source files beside the reports directory; the compiled component is the test project's own.
            host.WriteSource("Card.razor", "<h1>Card</h1>\n");
            host.WriteSource("Shared/Badge.razor", "<span />\n");
            host.WriteSource("obj/Generated.razor", "build output");
            host.WriteSource("Notes.cs", "// not editable");
            reportForge.AddRazorReport<Components.Card>("Cards/Card.razor");
        }
        if (permissiveCors)
            builder.Services.AddCors(c => c.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuthentication>("Test", null);
        builder.Services.AddAuthorizationBuilder().AddPolicy("Admins", p => p.RequireRole("admin"));

        var app = host._app = builder.Build();
        if (pathBase is not null) app.UsePathBase(pathBase);
        app.UseRouting();
        if (permissiveCors) app.UseCors();
        app.UseAuthentication();
        app.UseAuthorization();
        var studio = app.MapReportForgeStudio();
        if (requirePolicy) studio.RequireAuthorization("Admins");
        await app.StartAsync();

        host.Url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        host.Client = new HttpClient { BaseAddress = new Uri($"{host.Url}{pathBase}/report-studio/") };
        return host;
    }

    public string SourcePath(string relativePath) => Path.Combine(_temp.FullName, "Components", relativePath);

    public void WriteSource(string relativePath, string content)
    {
        var path = SourcePath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public void Write(string relativePath, string content)
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public Task<HttpResponseMessage> PostAsync(string path, object body, string? origin = null, bool header = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (header) request.Headers.Add("X-ReportForge", "1");
        if (origin is not null) request.Headers.Add("Origin", origin);
        return Client.SendAsync(request);
    }

    public Task StopAsync() => _app.StopAsync();

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
        _temp.Delete(recursive: true);
    }

    private sealed class CaptureProvider(System.Collections.Concurrent.ConcurrentQueue<string> sink) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Capture(sink);
        public void Dispose() { }

        private sealed class Capture(System.Collections.Concurrent.ConcurrentQueue<string> sink) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => sink.Enqueue($"{logLevel}: {formatter(state, exception)}");
        }
    }

    // The X-Role request header says who is signed in.
    private sealed class TestAuthentication(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers["X-Role"].ToString() is not { Length: > 0 } role)
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
