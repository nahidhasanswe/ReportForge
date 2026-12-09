using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AspNet.Core.ReportForge.Pdf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AspNet.Core.ReportForge.IntegrationTests;

public sealed class PdfContainmentTests
{
    /// <summary>Counts what reaches this machine over TCP and UDP.</summary>
    private sealed class Listener : IDisposable
    {
        private readonly TcpListener _tcp = new(IPAddress.Loopback, 0);
        private readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0));
        public ConcurrentQueue<string> Arrived { get; } = new();
        public int Tcp { get; }
        public int Udp { get; }

        public Listener(string response = "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")
        {
            _tcp.Start();
            Tcp = ((IPEndPoint)_tcp.LocalEndpoint).Port;
            Udp = ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    using var client = await _tcp.AcceptTcpClientAsync();
                    Arrived.Enqueue("tcp");
                    var stream = client.GetStream();
                    _ = await stream.ReadAsync(new byte[4096]);
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(response));
                }
            });
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    await _udp.ReceiveAsync();
                    Arrived.Enqueue("udp");
                }
            });
        }

        public void Dispose()
        {
            _tcp.Stop();
            _udp.Dispose();
        }
    }

    [Fact]
    public async Task Scripts_cannot_reach_other_hosts_by_side_doors()
    {
        using var other = new Listener();
        await using var host = new PdfHost();
        host.Write("Leak.cshtml", $$"""
            <p id="p">text</p>
            <script>
              const ws = "new WebSocket('ws://127.0.0.1:{{other.Tcp}}/worker')";
              new Worker(URL.createObjectURL(new Blob([ws])));
              try { new SharedWorker(URL.createObjectURL(new Blob(["fetch('http://127.0.0.1:{{other.Tcp}}/shared')"]))); } catch {}
              try { new WebSocket('ws://127.0.0.1:{{other.Tcp}}/page'); } catch {}
              const peer = new RTCPeerConnection({ iceServers: [{ urls: 'stun:127.0.0.1:{{other.Udp}}' }] });
              peer.createDataChannel('d');
              peer.createOffer().then(offer => peer.setLocalDescription(offer));
              setTimeout(() => document.body.insertAdjacentHTML('beforeend', '<i id="done">ready</i>'), 1500);
            </script>
            """);

        var pdf = await host.Engine.RenderPdfAsync("Leak.cshtml", null,
            new PdfRenderOptions { EnableJavaScript = true, WaitForSelector = "#done" });

        Assert.Contains("text", Pdf.Read(pdf)[0].Text);
        Assert.Empty(other.Arrived);
    }

    [Fact]
    public async Task A_resource_that_cannot_be_followed_does_not_stall_the_render()
    {
        using var broken = new Listener(
            "HTTP/1.1 302 Found\r\nLocation: http://[bad\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        await using var host = new PdfHost(o => o.AllowedHosts.Add("127.0.0.1"));
        host.Write("B.cshtml", $"<p>text</p><img src=\"http://127.0.0.1:{broken.Tcp}/x.png\">");
        var clock = Stopwatch.StartNew();

        var pdf = await host.Engine.RenderPdfAsync("B.cshtml", null, new PdfRenderOptions { Timeout = TimeSpan.FromSeconds(20) });

        Assert.Contains("text", Pdf.Read(pdf)[0].Text);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"took {clock.Elapsed}");
    }

    [Fact]
    public async Task A_redirected_stylesheet_finds_its_files_beside_where_it_ended_up()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var server = builder.Build();
        server.MapGet("/old.css", () => Results.Redirect("/new/place/style.css"));
        server.MapGet("/new/place/style.css", () => Results.Text("@import \"more.css\";", "text/css"));
        server.MapGet("/new/place/more.css", () => Results.Text("#x::after { content: 'FOUND-BESIDE' }", "text/css"));
        await server.StartAsync();
        var address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        await using var host = new PdfHost(o => o.AllowedHosts.Add("127.0.0.1"));
        host.Write("R.cshtml", $"<link rel=\"stylesheet\" href=\"{address}/old.css\"><p id=\"x\">text</p>");

        var pdf = await host.Engine.RenderPdfAsync("R.cshtml");

        Assert.Contains("FOUND-BESIDE", Pdf.Read(pdf)[0].Text);
    }

    [Fact]
    public async Task An_svg_sprite_still_draws_when_assets_are_inlined()
    {
        await using var host = new PdfHost(o => o.InlineLocalAssets = true);
        host.Write("s.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"><symbol id=\"i\" viewBox=\"0 0 200 40\">"
            + "<text x=\"0\" y=\"30\" font-size=\"30\">SPRITE</text></symbol></svg>");
        host.Write("S.cshtml", "<p>page</p><svg width=\"200\" height=\"40\"><use href=\"s.svg#i\"/></svg>");

        var pdf = await host.Engine.RenderPdfAsync("S.cshtml");

        Assert.Contains("SPRITE", Pdf.Read(pdf)[0].Text);
    }

    [Fact]
    public async Task A_redirected_stylesheet_keeps_its_own_encoding()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var server = builder.Build();
        server.MapGet("/old.css", () => Results.Redirect("/new/style.css"));
        server.MapGet("/new/style.css", () => Results.Bytes(
            Encoding.Latin1.GetBytes("@import 'more.css'; #x::after { content: 'caf\u00e9OK' }"), "text/css; charset=iso-8859-1"));
        server.MapGet("/new/more.css", () => Results.Text("#y::after { content: 'BESIDE' }", "text/css"));
        await server.StartAsync();
        var address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        await using var host = new PdfHost(o => o.AllowedHosts.Add("127.0.0.1"));
        host.Write("E.cshtml", $"<link rel=\"stylesheet\" href=\"{address}/old.css\"><p id=\"x\">a</p><p id=\"y\">b</p>");

        var text = Pdf.Read(await host.Engine.RenderPdfAsync("E.cshtml"))[0].Text;

        Assert.Contains("caf\u00e9OK", text);
        Assert.Contains("BESIDE", text);
    }

    [Fact]
    public async Task A_loop_of_redirects_is_reported_as_one_not_as_a_blocked_host()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var server = builder.Build();
        server.MapGet("/loop.css", () => Results.Redirect("/loop.css"));
        await server.StartAsync();
        var address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        await using var host = new PdfHost(o => o.AllowedHosts.Add("127.0.0.1"));
        host.Write("L.cshtml", $"<link rel=\"stylesheet\" href=\"{address}/loop.css\"><p>x</p>");

        await host.Engine.RenderPdfAsync("L.cshtml");

        Assert.Contains(host.Logs, m => m.Contains("too many redirects"));
        Assert.DoesNotContain(host.Logs, m => m.Contains("blocked request"));
    }

    [Fact]
    public async Task Letters_that_share_bytes_with_spaces_survive_in_a_redirected_stylesheet()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var server = builder.Build();
        server.MapGet("/old.css", () => Results.Redirect("/new/style.css"));
        // à ends in the byte A0, х in 85 and Р in A0: as .NET sees them, white space.
        server.MapGet("/new/style.css", () => Results.Text(
            "@import 'à.css'; @import url(\"х.css\"); @import url(Р.css);", "text/css; charset=utf-8"));
        server.MapGet("/new/à.css", () => Results.Text("#a::after { content: 'GOT-A' }", "text/css"));
        server.MapGet("/new/х.css", () => Results.Text("#b::after { content: 'GOT-B' }", "text/css"));
        server.MapGet("/new/Р.css", () => Results.Text("#c::after { content: 'GOT-C' }", "text/css"));
        await server.StartAsync();
        var address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        await using var host = new PdfHost(o => o.AllowedHosts.Add("127.0.0.1"));
        host.Write("U.cshtml", $"<link rel=\"stylesheet\" href=\"{address}/old.css\"><p id=\"a\">1</p><p id=\"b\">2</p><p id=\"c\">3</p>");

        var text = Pdf.Read(await host.Engine.RenderPdfAsync("U.cshtml"))[0].Text;

        Assert.Contains("GOT-A", text);
        Assert.Contains("GOT-B", text);
        Assert.Contains("GOT-C", text);
    }

    [Fact]
    public async Task A_frozen_browser_is_replaced_even_if_callers_give_up_first()
    {
        if (OperatingSystem.IsWindows()) return; // needs SIGSTOP
        await using var host = new PdfHost();
        host.Write("Ok.cshtml", "<p>fine</p>");
        await host.Engine.RenderPdfAsync("Ok.cshtml");
        var browser = await host.Services.GetRequiredService<ChromiumBrowserProvider>().GetAsync(default);
        var session = await browser.NewBrowserCDPSessionAsync();
        var processes = (await session.SendAsync("SystemInfo.getProcessInfo"))!.Value.GetProperty("processInfo");
        var pid = processes.EnumerateArray().First(p => p.GetProperty("type").GetString() == "browser").GetProperty("id").GetInt32();
        void Signal(string name) => Process.Start("kill", [name, pid.ToString()]).WaitForExit();

        Signal("-STOP");
        try
        {
            byte[]? pdf = null;
            for (var attempt = 0; attempt < 5 && pdf is null; attempt++)
            {
                using var impatient = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try { pdf = await host.Engine.RenderPdfAsync("Ok.cshtml", null, cancellationToken: impatient.Token); }
                catch (OperationCanceledException) { await Task.Delay(1000); }
            }
            Assert.NotNull(pdf);
        }
        finally
        {
            Signal("-KILL");
        }
    }

    [Fact]
    public async Task A_frozen_browser_is_replaced()
    {
        if (OperatingSystem.IsWindows()) return; // needs SIGSTOP
        await using var host = new PdfHost();
        host.Write("Ok.cshtml", "<p>fine</p>");
        await host.Engine.RenderPdfAsync("Ok.cshtml");
        var browser = await host.Services.GetRequiredService<ChromiumBrowserProvider>().GetAsync(default);
        var session = await browser.NewBrowserCDPSessionAsync();
        var processes = (await session.SendAsync("SystemInfo.getProcessInfo"))!.Value.GetProperty("processInfo");
        var pid = processes.EnumerateArray().First(p => p.GetProperty("type").GetString() == "browser").GetProperty("id").GetInt32();
        void Signal(string name) => Process.Start("kill", [name, pid.ToString()]).WaitForExit();

        Signal("-STOP");
        try
        {
            var quick = new PdfRenderOptions { Timeout = TimeSpan.FromSeconds(3) };
            await Assert.ThrowsAsync<ReportPdfException>(() => host.Engine.RenderPdfAsync("Ok.cshtml", null, quick));

            // Within a few seconds a new browser takes over.
            byte[]? pdf = null;
            for (var attempt = 0; attempt < 5 && pdf is null; attempt++)
            {
                try { pdf = await host.Engine.RenderPdfAsync("Ok.cshtml", null, quick); }
                catch (ReportPdfException) { await Task.Delay(1000); }
            }
            Assert.NotNull(pdf);
        }
        finally
        {
            Signal("-KILL");
        }
    }
}
