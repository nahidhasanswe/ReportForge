using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace AspNet.Core.ReportForge.Authentication.StudioTests;

public sealed class StudioSessionTests : IAsyncLifetime
{
    private SessionHost _host = null!;
    public async Task InitializeAsync() => _host = await SessionHost.StartAsync();
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private static HttpRequestMessage Request(HttpMethod method, string path, string? bearer = null, string? apiKey = null,
        bool csrf = true, string? origin = null, string? fetchSite = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (csrf) request.Headers.Add("X-ReportForge", "1");
        if (bearer is not null) request.Headers.Add("Authorization", "Bearer " + bearer);
        if (apiKey is not null) request.Headers.Add("X-Api-Key", apiKey);
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (fetchSite is not null) request.Headers.Add("Sec-Fetch-Site", fetchSite);
        return request;
    }

    [Fact]
    public async Task Studio_api_refuses_without_a_session()
    {
        using var client = _host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/reports")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/session")).StatusCode);
    }

    [Fact]
    public async Task Studio_api_refuses_a_bearer_token_sent_straight_to_it()
    {
        using var client = _host.NewClient();
        var response = await client.SendAsync(Request(HttpMethod.Get, "api/reports", bearer: "good"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_valid_credential_is_exchanged_for_the_session_cookie(bool bearer)
    {
        using var client = _host.NewClient();
        var response = await client.SendAsync(bearer
            ? Request(HttpMethod.Post, "api/session", bearer: "good")
            : Request(HttpMethod.Post, "api/session", apiKey: "good"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"),
            c => c.StartsWith("ReportForge.Session=") && c.Contains("httponly", StringComparison.OrdinalIgnoreCase));

        // The cookie now opens the studio API, and no credential is sent.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("api/reports")).StatusCode);

        var user = await client.GetFromJsonAsync<JsonElement>("api/session");
        Assert.Equal("u1", user.GetProperty("id").GetString());
        Assert.Equal("acme", user.GetProperty("tenant").GetString());
        Assert.Equal(["ReportAdmin", "Viewer"], user.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!));
    }

    [Fact]
    public async Task The_response_never_echoes_the_credential_and_the_log_never_holds_it()
    {
        using var client = _host.NewClient();
        var ok = await client.SendAsync(Request(HttpMethod.Post, "api/session", bearer: "good"));
        var bad = await client.SendAsync(Request(HttpMethod.Post, "api/session", bearer: "s3cret-wrong"));
        Assert.DoesNotContain("Bearer", await ok.Content.ReadAsStringAsync());
        Assert.DoesNotContain("s3cret-wrong", await bad.Content.ReadAsStringAsync());
        Assert.DoesNotContain(ok.Headers.Concat(bad.Headers).SelectMany(h => h.Value), v => v.Contains("s3cret-wrong"));
        Assert.DoesNotContain(_host.Logs, l => l.Contains("s3cret-wrong"));
    }

    [Fact]
    public async Task Bad_or_missing_credentials_are_refused_with_401_and_no_cookie()
    {
        using var client = _host.NewClient();
        foreach (var request in new[]
                 {
                     Request(HttpMethod.Post, "api/session", bearer: "wrong"),
                     Request(HttpMethod.Post, "api/session", apiKey: "wrong"),
                     Request(HttpMethod.Post, "api/session"),
                 })
        {
            var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.False(response.Headers.Contains("Set-Cookie"));
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/reports")).StatusCode);
    }

    [Fact]
    public async Task Exchange_without_the_csrf_header_is_refused()
    {
        using var client = _host.NewClient();
        var response = await client.SendAsync(Request(HttpMethod.Post, "api/session", bearer: "good", csrf: false));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Theory]
    [InlineData("https://evil.example", null)]
    [InlineData(null, "cross-site")]
    [InlineData(null, "same-site")]
    public async Task Cross_site_exchange_is_refused(string? origin, string? fetchSite)
    {
        using var client = _host.NewClient();
        var response = await client.SendAsync(Request(HttpMethod.Post, "api/session", bearer: "good", origin: origin, fetchSite: fetchSite));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task Same_origin_browser_headers_are_accepted()
    {
        using var client = _host.NewClient();
        var origin = new Uri(_host.Url).GetLeftPart(UriPartial.Authority);
        var response = await client.SendAsync(Request(HttpMethod.Post, "api/session", bearer: "good", origin: origin, fetchSite: "same-origin"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("DELETE", "api/session")]
    [InlineData("POST", "api/session/logout")]
    public async Task Logout_clears_the_session(string method, string path)
    {
        using var client = _host.NewClient();
        await client.SendAsync(Request(HttpMethod.Post, "api/session", bearer: "good"));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("api/reports")).StatusCode);

        var response = await client.SendAsync(Request(new HttpMethod(method), path));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/reports")).StatusCode);
    }

    [Fact]
    public async Task Logout_without_the_csrf_header_is_refused_and_keeps_the_session()
    {
        using var client = _host.NewClient();
        await client.SendAsync(Request(HttpMethod.Post, "api/session", bearer: "good"));
        var response = await client.SendAsync(Request(HttpMethod.Delete, "api/session", csrf: false));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("api/reports")).StatusCode);
    }

    [Fact]
    public async Task Unauthorized_answer_names_the_api_key_header_for_the_sign_in_screen()
    {
        using var client = _host.NewClient();
        var body = await (await client.GetAsync("api/session")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("X-Api-Key", body.GetProperty("apiKeyHeader").GetString());
    }

    [Fact]
    public async Task Unauthorized_answer_lists_only_the_sign_in_methods_the_host_registered()
    {
        using var client = _host.NewClient();
        var body = await (await client.GetAsync("api/session")).Content.ReadFromJsonAsync<JsonElement>();
        var methods = body.GetProperty("methods").EnumerateArray().Select(m => m.GetString()).ToArray();
        // The test host registers only cookie and a custom scheme, so no credential method is offered.
        Assert.Equal(JsonValueKind.Array, body.GetProperty("methods").ValueKind);
        Assert.Empty(methods);
        Assert.Empty(body.GetProperty("challenges").EnumerateArray());
    }

    [Fact]
    public async Task Works_under_a_path_base()
    {
        await using var host = await SessionHost.StartAsync("/app");
        using var client = host.NewClient();
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Request(HttpMethod.Post, "api/session", bearer: "good"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("api/reports")).StatusCode);
    }
}
