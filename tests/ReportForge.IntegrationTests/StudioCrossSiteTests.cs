using System.Net;

namespace AspNet.Core.ReportForge.IntegrationTests;

/// <summary>
/// A host application may allow any origin with CORS. That must not let a page on another site read the
/// studio's templates, samples or events.
/// </summary>
public sealed class StudioCrossSiteTests : IAsyncLifetime
{
    private StudioHost _host = null!;

    public async Task InitializeAsync() => _host = await StudioHost.StartAsync(editing: true, permissiveCors: true);
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private Task<HttpResponseMessage> Get(string path, string? origin = null, string? fetchSite = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (fetchSite is not null) request.Headers.Add("Sec-Fetch-Site", fetchSite);
        return _host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    [Theory]
    [InlineData("api/reports")]
    [InlineData("api/files")]
    [InlineData("api/file?path=Plain.cshtml")]
    [InlineData("api/sample?report=Sales%2FOrder.cshtml")]
    [InlineData("api/watch")]
    public async Task A_page_on_another_site_cannot_read(string path)
    {
        using var byOrigin = await Get(path, origin: "https://evil.example");
        using var bySite = await Get(path, fetchSite: "cross-site");
        using var bySameSite = await Get(path, fetchSite: "same-site");

        Assert.All([byOrigin, bySite, bySameSite], r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("same-origin", null)]
    [InlineData("none", null)]
    [InlineData("same-origin", "own")]
    public async Task The_studio_itself_can_read(string? fetchSite, string? origin)
    {
        using var response = await Get("api/reports", origin == "own" ? _host.Url : null, fetchSite);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task A_page_load_by_link_or_redirect_is_allowed_for_the_return_from_a_sign_in_provider()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "api/reports");
        request.Headers.Add("Sec-Fetch-Site", "cross-site");
        request.Headers.Add("Sec-Fetch-Mode", "navigate");
        request.Headers.Add("Sec-Fetch-Dest", "document");
        using var response = await _host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task A_script_fetch_from_another_site_is_still_refused()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "api/reports");
        request.Headers.Add("Sec-Fetch-Site", "cross-site");
        request.Headers.Add("Sec-Fetch-Mode", "cors");
        request.Headers.Add("Sec-Fetch-Dest", "empty");
        using var response = await _host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
