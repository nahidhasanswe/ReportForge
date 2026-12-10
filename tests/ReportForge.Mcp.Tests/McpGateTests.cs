using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AspNet.Core.ReportForge.Mcp.Tests;

/// <summary>An application as a shared server would run it: not Development, a fake <c>Test</c> scheme, the MCP gate open.</summary>
internal sealed class McpGateHost : IAsyncDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("reportforge-mcp-gate-");
    private WebApplication _app = null!;

    public string Url { get; private set; } = "";
    public ConcurrentQueue<string> Logs { get; } = new();

    public void Write(string relativePath, string content) =>
        File.WriteAllText(Path.Combine(_temp.FullName, "Reports", relativePath), content);

    /// <param name="policy">"none": no authorization on the endpoint; "auth": authenticated users; "open": a policy anonymous callers pass.</param>
    public static async Task<McpGateHost> StartAsync(
        bool allowOutside = true, string policy = "auth", string environment = "Production", bool simulateRemoteHttps = true)
    {
        var host = new McpGateHost();
        try
        {
            var reports = Directory.CreateDirectory(Path.Combine(host._temp.FullName, "Reports")).FullName;
            File.WriteAllText(Path.Combine(reports, "Two.cshtml"), "<p>first @Model.Word</p>");
            File.WriteAllText(Path.Combine(reports, "Two.sample.json"), """{ "Word": "SAMPLE" }""");

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ApplicationName = typeof(McpGateHost).Assembly.GetName().Name,
                ContentRootPath = host._temp.FullName,
                EnvironmentName = environment,
            });
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(new Capture(host.Logs));
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddReportForge().AddPlaywrightPdfConverter().AddReportForgeMcp(o => o.AllowOutsideDevelopment = allowOutside);
            builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuthentication>("Test", null);
            builder.Services.AddAuthorizationBuilder()
                .AddPolicy("Mcp", p => p.AddAuthenticationSchemes("Test").RequireAuthenticatedUser())
                .AddPolicy("Open", p => p.AddAuthenticationSchemes("Test").RequireAssertion(_ => true));

            var app = host._app = builder.Build();
            if (simulateRemoteHttps)
            {
                // What a TLS-terminating proxy and the forwarded headers middleware would leave behind.
                app.Use((http, next) =>
                {
                    http.Request.Scheme = "https";
                    http.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.9");
                    return next(http);
                });
            }
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            var mcp = app.MapReportForgeMcp();
            if (policy == "auth") mcp.RequireAuthorization("Mcp");
            else if (policy == "open") mcp.RequireAuthorization("Open");
            await app.StartAsync();
            host.Url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    public Task<McpClient> ConnectAsync(string user, string? tenant = null) => McpClient.CreateAsync(new HttpClientTransport(
        new HttpClientTransportOptions
        {
            Endpoint = new Uri(Url + "/report-mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = tenant is null
                ? new Dictionary<string, string> { ["X-User"] = user }
                : new Dictionary<string, string> { ["X-User"] = user, ["X-Tenant"] = tenant },
        }),
        // Ask for one protocol version instead of letting the client try a newer one first: on a busy runner the
        // client's retry sent the newer version in the header and the older one in the body, and the server refused it.
        new McpClientOptions { ProtocolVersion = "2025-11-25" });

    public async Task<HttpResponseMessage> Probe(string? user = null, string? origin = null, string? fetchSite = null)
    {
        using var client = new HttpClient();
        var request = new HttpRequestMessage(HttpMethod.Post, Url + "/report-mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Accept", "application/json, text/event-stream");
        if (user is not null) request.Headers.Add("X-User", user);
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (fetchSite is not null) request.Headers.Add("Sec-Fetch-Site", fetchSite);
        // A caller that came through a proxy, as a shared server would see them.
        request.Headers.Add("X-Forwarded-For", "203.0.113.9");
        return await client.SendAsync(request);
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
        _temp.Delete(recursive: true);
    }

    // X-User and X-Tenant request headers say who is signed in.
    private sealed class TestAuthentication(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers["X-User"].ToString() is not { Length: > 0 } user)
                return Task.FromResult(AuthenticateResult.NoResult());
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, user) };
            if (Request.Headers["X-Tenant"].ToString() is { Length: > 0 } tenant) claims.Add(new Claim("tenant", tenant));
            return Task.FromResult(AuthenticateResult.Success(
                new(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }

    private sealed class Capture(ConcurrentQueue<string> sink) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Sink(sink);
        public void Dispose() { }

        private sealed class Sink(ConcurrentQueue<string> sink) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => sink.Enqueue(formatter(state, exception));
        }
    }
}

public sealed class McpGateTests
{
    [Fact]
    public async Task The_option_without_a_policy_stops_the_application_from_starting()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => McpGateHost.StartAsync(policy: "none"));

        Assert.Contains("AllowOutsideDevelopment", ex.Message);
        Assert.Contains("RequireAuthorization", ex.Message);
    }

    [Fact]
    public async Task With_a_policy_a_remote_signed_in_caller_may_use_the_tools_outside_Development()
    {
        await using var host = await McpGateHost.StartAsync();
        await using var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(host.Url + "/report-mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["X-User"] = "alice" },
        }));

        var result = await client.CallToolAsync("render_html", new Dictionary<string, object?> { ["report"] = "Two.cshtml" });

        Assert.NotEqual(true, result.IsError);
        Assert.Contains("first SAMPLE", string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
        Assert.Contains(host.Logs, l => l.Contains("MCP tool") && l.Contains("alice"));
    }

    [Fact]
    public async Task Outside_Development_a_failing_tool_does_not_reveal_its_detail()
    {
        await using var host = await McpGateHost.StartAsync();
        host.Write("Boom.cshtml", "@{ throw new InvalidOperationException(\"secret-detail\"); }");
        await using var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(host.Url + "/report-mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["X-User"] = "alice" },
        }));

        var result = await client.CallToolAsync("render_html", new Dictionary<string, object?> { ["report"] = "Boom.cshtml" });

        Assert.True(result.IsError);
        Assert.DoesNotContain("secret-detail", string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
        Assert.Contains(host.Logs, l => l.Contains("secret-detail") || l.Contains("MCP tool"));
    }

    [Fact]
    public async Task Callers_the_policy_refuses_get_no_answer()
    {
        await using var host = await McpGateHost.StartAsync();

        using var anonymous = await host.Probe();
        using var signedIn = await host.Probe(user: "alice");

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
    }

    [Fact]
    public async Task A_policy_that_lets_anonymous_callers_pass_still_gets_a_challenge()
    {
        await using var host = await McpGateHost.StartAsync(policy: "open");

        using var anonymous = await host.Probe();

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Contains("Bearer", anonymous.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task Browser_pages_of_other_sites_and_plain_http_are_refused_even_for_signed_in_callers()
    {
        await using var host = await McpGateHost.StartAsync();
        await using var plain = await McpGateHost.StartAsync(simulateRemoteHttps: false);

        using var foreign = await host.Probe(user: "alice", origin: "https://attacker.test");
        using var crossSite = await host.Probe(user: "alice", fetchSite: "cross-site");
        using var sameHost = await host.Probe(user: "alice", origin: host.Url);
        using var http = await plain.Probe(user: "alice");

        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, crossSite.StatusCode);
        Assert.Equal(HttpStatusCode.OK, sameHost.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, http.StatusCode);
    }

    [Fact]
    public async Task Without_the_option_a_policy_changes_nothing()
    {
        // Production, remote and through a proxy: refused as before, signed in or not.
        await using var host = await McpGateHost.StartAsync(allowOutside: false);
        await using var development = await McpGateHost.StartAsync(allowOutside: false, environment: "Development", simulateRemoteHttps: false);

        using var signedIn = await host.Probe(user: "alice");
        using var anonymous = await host.Probe();
        using var viaProxy = await development.Probe(user: "alice");

        Assert.Equal(HttpStatusCode.Forbidden, signedIn.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode); // the policy's own answer, from the middleware
        Assert.Equal(HttpStatusCode.Forbidden, viaProxy.StatusCode); // a proxy header in Development is still refused
    }

    [Fact]
    public async Task A_user_with_a_tenant_renders_only_for_that_tenant()
    {
        await using var host = await McpGateHost.StartAsync();
        await using var client = await host.ConnectAsync("alice", tenant: "acme");

        var own = await client.CallToolAsync("render_html", new Dictionary<string, object?> { ["report"] = "Two.cshtml", ["tenant"] = "acme" });
        var implicitOwn = await client.CallToolAsync("render_html", new Dictionary<string, object?> { ["report"] = "Two.cshtml" });
        var other = await client.CallToolAsync("render_html", new Dictionary<string, object?> { ["report"] = "Two.cshtml", ["tenant"] = "globex" });

        Assert.NotEqual(true, own.IsError);
        Assert.NotEqual(true, implicitOwn.IsError);
        Assert.True(other.IsError);
        Assert.Contains("own tenant", string.Concat(other.Content.OfType<TextContentBlock>().Select(c => c.Text)));
    }
}
