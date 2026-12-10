using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AspNet.Core.ReportForge.Authentication.StudioTests;

public class ChallengeEndpointTests
{
    private sealed class FakeNegotiate(IOptionsMonitor<AuthenticationSchemeOptions> o, ILoggerFactory l, UrlEncoder e)
        : AuthenticationHandler<AuthenticationSchemeOptions>(o, l, e)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(Request.Headers.Authorization.ToString() == "Negotiate ticket"
                ? AuthenticateResult.Success(new(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "DOMAIN\\ann")], "Negotiate")), "Negotiate"))
                : AuthenticateResult.NoResult());

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            Response.Headers.WWWAuthenticate = "Negotiate";
            return Task.CompletedTask;
        }
    }

    private static async Task<(WebApplication App, HttpClient Client)> StartAsync(bool oidc, bool windows)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var auth = builder.Services.AddReportForgeAuthentication()
            .AddCookie(o => o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest);
        if (oidc)
            auth.AddOpenIdConnect(o =>
            {
                o.Authority = "https://idp.test";
                o.ClientId = "reportforge";
                o.Configuration = new OpenIdConnectConfiguration { Issuer = "https://idp.test", AuthorizationEndpoint = "https://idp.test/authorize" };
            });
        if (windows)
            builder.Services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, FakeNegotiate>("Negotiate", _ => { });
        var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapStudioSessionEndpoints();
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = true }) { BaseAddress = new Uri(address) };
        return (app, client);
    }

    private const string Challenge = "/report-studio/api/session/challenge";

    [Fact]
    public async Task Oidc_redirects_to_the_identity_provider()
    {
        var (app, client) = await StartAsync(oidc: true, windows: false);
        await using var _ = app;
        var response = await client.GetAsync($"{Challenge}?provider=oidc&returnUrl=/report-studio/");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("https://idp.test/authorize", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Unconfigured_or_unknown_provider_is_rejected()
    {
        var (app, client) = await StartAsync(oidc: false, windows: false);
        await using var _ = app;
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Challenge}?provider=oidc")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Challenge}?provider=windows")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Challenge}?provider=nope")).StatusCode);
    }

    [Fact]
    public async Task Windows_challenges_then_signs_in_to_the_cookie_and_redirects()
    {
        var (app, client) = await StartAsync(oidc: false, windows: true);
        await using var _ = app;
        var first = await client.GetAsync($"{Challenge}?provider=windows");
        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);
        Assert.Contains("Negotiate", first.Headers.WwwAuthenticate.ToString());

        var request = new HttpRequestMessage(HttpMethod.Get, $"{Challenge}?provider=windows&returnUrl=/report-studio/x");
        request.Headers.TryAddWithoutValidation("Authorization", "Negotiate ticket");
        var second = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, second.StatusCode);
        Assert.Equal("/report-studio/x", second.Headers.Location!.OriginalString);
        Assert.Contains(second.Headers.GetValues("Set-Cookie"), c => c.Contains(".AspNetCore.", StringComparison.Ordinal) || c.Length > 0);

        var me = await client.GetAsync("/report-studio/api/session");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [Theory]
    [InlineData("//evil.test")]
    [InlineData("/\\evil.test")]
    [InlineData("https://evil.test/")]
    [InlineData("/\t/evil.test")]
    [InlineData("/\n/evil.test")]
    public async Task A_non_local_return_url_falls_back_to_the_studio_root(string returnUrl)
    {
        var (app, client) = await StartAsync(oidc: false, windows: true);
        await using var _ = app;
        var request = new HttpRequestMessage(HttpMethod.Get, $"{Challenge}?provider=windows&returnUrl={Uri.EscapeDataString(returnUrl)}");
        request.Headers.TryAddWithoutValidation("Authorization", "Negotiate ticket");
        var response = await client.SendAsync(request);
        Assert.Equal("/report-studio/", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task The_401_body_lists_the_available_challenges()
    {
        var (app, client) = await StartAsync(oidc: true, windows: true);
        await using var _ = app;
        var response = await client.GetAsync("/report-studio/api/session");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var challenges = json.RootElement.GetProperty("challenges").EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Equal(["oidc", "windows"], challenges);
    }
}
