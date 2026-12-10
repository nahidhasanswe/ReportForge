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

namespace AspNet.Core.ReportForge.Authentication.Tests;

/// <summary>
/// Signs in a request that carries an <c>X-Auth</c> header of the form <c>scheme|user|issuer|tenant|role,role</c>, but only
/// for the scheme the header names. Any scheme name can be registered with it, so tests choose which schemes exist.
/// </summary>
internal sealed class FakeAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var parts = Request.Headers["X-Auth"].ToString().Split('|');
        if (parts.Length != 5 || parts[0] != Scheme.Name) return Task.FromResult(AuthenticateResult.NoResult());

        var (user, issuer, tenant, roles) = (parts[1], parts[2], parts[3], parts[4]);
        var claims = new List<Claim>();
        if (user.Length > 0) claims.Add(new Claim(ClaimTypes.NameIdentifier, user, ClaimValueTypes.String, issuer));
        if (tenant.Length > 0) claims.Add(new Claim("tenant", tenant, ClaimValueTypes.String, issuer));
        claims.AddRange(roles.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(r => new Claim(ClaimTypes.Role, r, ClaimValueTypes.String, issuer)));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }
}

/// <summary>Answers every conversion with a tiny fixed document.</summary>
internal sealed class InstantConverter : IPdfConverter
{
    public Task<byte[]> ConvertAsync(PdfConversionRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult("%PDF-fake"u8.ToArray());

    public async Task ConvertToStreamAsync(PdfConversionRequest request, Stream destination, CancellationToken cancellationToken = default) =>
        await destination.WriteAsync(await ConvertAsync(request, cancellationToken), cancellationToken);
}

/// <summary>
/// An application on a loopback port with ReportForge authentication and one probe endpoint per surface:
/// <c>/studio</c>, <c>/queue-probe</c>, <c>/mcp</c> and <c>/admin</c>, plus <c>/whoami</c> (queue policy) that echoes the
/// claims accessor. Later schemes (API key, JWT, basic, auto) plug in through <c>schemes</c>.
/// </summary>
internal sealed class AuthHost : IAsyncDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("reportforge-auth-");
    private WebApplication _app = null!;

    public HttpClient Client { get; private set; } = null!;
    public IServiceProvider Services => _app.Services;

    /// <param name="schemes">Registers schemes on the builder; <c>UseDefaultPolicies</c> is added afterwards.</param>
    /// <param name="options">Authentication options.</param>
    /// <param name="queue">Also add the background queue and map its endpoints under <c>/api/reports</c>.</param>
    /// <param name="useDefaultPolicies">False leaves the policies unregistered.</param>
    /// <param name="map">Extra endpoints.</param>
    public static async Task<AuthHost> StartAsync(
        Action<ReportForgeAuthenticationBuilder> schemes, Action<ReportForgeAuthenticationOptions>? options = null,
        bool queue = false, bool useDefaultPolicies = true, Action<WebApplication>? map = null)
    {
        var host = new AuthHost();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(AuthHost).Assembly.GetName().Name,
            ContentRootPath = host._temp.FullName,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var auth = builder.Services.AddReportForgeAuthentication(options);
        schemes(auth);
        if (useDefaultPolicies) auth.UseDefaultPolicies();

        if (queue)
        {
            var reports = Directory.CreateDirectory(Path.Combine(host._temp.FullName, "Reports"));
            File.WriteAllText(Path.Combine(reports.FullName, "Hello.cshtml"), "<h1>Hello</h1>");
            builder.Services.AddSingleton<IPdfConverter>(new InstantConverter());
            builder.Services.AddReportForge().AddBackgroundReportQueue();
        }

        var app = host._app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/studio", () => "studio").RequireReportForge(ReportForgeSurface.Studio);
        app.MapGet("/queue-probe", () => "queue").RequireReportForge(ReportForgeSurface.Queue);
        app.MapGet("/mcp", () => "mcp").RequireReportForge(ReportForgeSurface.Mcp);
        app.MapGet("/admin", () => "admin").RequireAuthorization(ReportForgePolicies.Admin);
        app.MapGet("/whoami", (IReportUserAccessor user) => Results.Json(new { user.UserId, user.Tenant, user.Roles }))
            .RequireReportForge(ReportForgeSurface.Queue);
        if (queue)
        {
            // The authorizer chooses render settings; this one lets everybody print.
            app.MapReportQueueEndpoints("/api/reports", (_, _) => ValueTask.FromResult<PdfRenderOptions?>(new PdfRenderOptions()))
                .RequireReportForge(ReportForgeSurface.Queue);
        }
        map?.Invoke(app);
        await app.StartAsync();

        var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        host.Client = new HttpClient { BaseAddress = new Uri(url) };
        return host;
    }

    /// <summary>The <c>X-Auth</c> header value that signs in through <paramref name="scheme"/>.</summary>
    public static string As(string scheme, string user = "alice", string issuer = "idp", string tenant = "", string roles = "") =>
        $"{scheme}|{user}|{issuer}|{tenant}|{roles}";

    public Task<HttpResponseMessage> Send(HttpMethod method, string path, string? auth = null, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        if (auth is not null) request.Headers.Add("X-Auth", auth);
        return Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    public Task<HttpResponseMessage> Get(string path, string? auth = null) => Send(HttpMethod.Get, path, auth);

    /// <summary>The status code of <c>GET path</c>.</summary>
    public async Task<int> Status(string path, string? auth = null)
    {
        using var response = await Get(path, auth);
        return (int)response.StatusCode;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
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
}

internal static class Fake
{
    /// <summary>Registers fake schemes under the given names.</summary>
    public static Action<ReportForgeAuthenticationBuilder> Schemes(params string[] names) => auth =>
    {
        foreach (var name in names) auth.AddScheme<FakeAuthentication, AuthenticationSchemeOptions>(name);
    };
}
