using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AspNet.Core.ReportForge.Authentication.StudioTests;

/// <summary>
/// An in-process application with a fake <c>Test</c> scheme (credential: <c>Authorization: Bearer good</c> or header
/// <c>X-Api-Key: good</c>), the studio cookie, the session endpoints and a stand-in studio API behind the Studio policy.
/// </summary>
public sealed class SessionHost : IAsyncDisposable
{
    private WebApplication _app = null!;

    public ConcurrentQueue<string> Logs { get; } = new();
    public string Url { get; private set; } = "";

    public static async Task<SessionHost> StartAsync(string? pathBase = null)
    {
        var host = new SessionHost();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new CaptureProvider(host.Logs));
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddReportForgeAuthentication()
            .AddCookie(o => o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest)
            .AddScheme<TestAuthentication, AuthenticationSchemeOptions>("Test");
        // UseDefaultPolicies() currently throws (TryAddEnumerable with a factory descriptor), so mirror the Studio policy.
        builder.Services.AddAuthorizationBuilder().AddPolicy(ReportForgePolicies.Studio, p =>
            p.AddAuthenticationSchemes(ReportForgeSchemes.Cookie).RequireAuthenticatedUser());

        var app = host._app = builder.Build();
        if (pathBase is not null) app.UsePathBase(pathBase);
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapStudioSessionEndpoints();
        // Stand-in for the studio API: only the session cookie gets in.
        app.MapGet("/report-studio/api/reports", () => "[]").RequireAuthorization(ReportForgePolicies.Studio);
        await app.StartAsync();
        host.Url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()
                   + pathBase + "/report-studio/";
        return host;
    }

    /// <summary>A client with its own cookie jar.</summary>
    public HttpClient NewClient() => new(new HttpClientHandler { UseCookies = true }) { BaseAddress = new Uri(Url) };

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private sealed class TestAuthentication(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var bearer = Request.Headers.Authorization.ToString();
            var key = Request.Headers["X-Api-Key"].ToString();
            if (bearer.Length == 0 && key.Length == 0) return Task.FromResult(AuthenticateResult.NoResult());
            if (bearer != "Bearer good" && key != "good") return Task.FromResult(AuthenticateResult.Fail("bad credential"));
            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "u1"), new Claim("tenant", "acme"), new Claim(ClaimTypes.Role, "ReportAdmin"), new Claim(ClaimTypes.Role, "Viewer")],
                Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    private sealed class CaptureProvider(ConcurrentQueue<string> sink) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Capture(sink);
        public void Dispose() { }

        private sealed class Capture(ConcurrentQueue<string> sink) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => sink.Enqueue($"{logLevel}: {formatter(state, exception)}");
        }
    }
}
