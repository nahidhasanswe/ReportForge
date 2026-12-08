using System.Net;
using System.Net.Http.Json;

namespace AspNet.Core.ReportForge.IntegrationTests;

/// <summary>
/// A website can point its own name at a developer's machine (DNS rebinding). The browser then treats the studio
/// as part of that site, so the name asked for is the only thing that gives it away.
/// </summary>
public sealed class StudioHostNameTests
{
    private static async Task<HttpStatusCode> Create(StudioHost studio, string host)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "api/file/new")
        {
            Content = JsonContent.Create(new { path = "x.cshtml" }),
        };
        request.Headers.Host = host;
        request.Headers.Add("Origin", "http://" + host);
        request.Headers.Add("X-ReportForge", "1");
        return (await studio.Client.SendAsync(request)).StatusCode;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_foreign_name_is_refused_even_with_remote_access(bool remoteAccess)
    {
        await using var studio = await StudioHost.StartAsync(editing: true, remoteAccess: remoteAccess);

        Assert.Equal(HttpStatusCode.Forbidden, await Create(studio, "evil.example"));
        Assert.False(File.Exists(Path.Combine(studio.Root, "x.cshtml")));
    }

    [Fact]
    public async Task A_configured_name_is_accepted_with_remote_access_only()
    {
        await using var remote = await StudioHost.StartAsync(editing: true, remoteAccess: true, hostName: "DevBox.local");
        await using var local = await StudioHost.StartAsync(editing: true, hostName: "devbox.local");

        Assert.Equal(HttpStatusCode.OK, await Create(remote, "devbox.local:5000"));
        Assert.Equal(HttpStatusCode.Forbidden, await Create(local, "devbox.local"));
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("192.168.1.20")]
    [InlineData("[fd00::5]")]
    public async Task Remote_access_accepts_addresses(string host)
    {
        await using var studio = await StudioHost.StartAsync(editing: true, remoteAccess: true);

        Assert.Equal(HttpStatusCode.OK, await Create(studio, host));
    }
}
