using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AspNet.Core.ReportForge.Tests;

public abstract class AuthoringFixture : IAsyncLifetime
{
    protected const string Png =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("reportforge-authoring-");
    private WebApplication _app = null!;

    protected string Root => Path.Combine(_temp.FullName, "Reports");
    protected IReportEngine Engine => _app.Services.GetRequiredService<IReportEngine>();
    protected IReportAssetProvider Assets => _app.Services.GetRequiredService<IReportAssetProvider>();
    protected IReportCatalog Catalog => _app.Services.GetRequiredService<IReportCatalog>();
    protected virtual void Configure(ReportForgeOptions options) { }

    protected void Write(string path, string content) => Write(path, Encoding.UTF8.GetBytes(content));

    protected void Write(string path, byte[] content)
    {
        var full = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, content);
    }

    public virtual Task InitializeAsync()
    {
        Write("_ViewImports.cshtml", "@inject AspNet.Core.ReportForge.ReportRazorHelper Report\n");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(AuthoringFixture).Assembly.GetName().Name,
            ContentRootPath = _temp.FullName
        });
        builder.Logging.ClearProviders();
        builder.Services.AddReportForge(Configure);
        _app = builder.Build();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        _temp.Delete(recursive: true);
    }
}

public sealed class TenantTests : AuthoringFixture
{
    private static RenderOptions Tenant(string? key) => new() { Tenant = key };

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        Write("_Layouts/_Frame.cshtml", "<main>shared-layout @RenderBody()</main>");
        Write("_Partials/_Foot.cshtml", "<i>shared-foot</i>");
        Write("Bill/Bill.cshtml", "@{ Layout = \"_Frame\"; }<p>shared-bill</p>@await Html.PartialAsync(\"_Foot\")");
        Write("_Tenants/acme/Bill/Bill.cshtml", "@{ Layout = \"_Frame\"; }<p>acme-bill</p>@await Html.PartialAsync(\"_Foot\")");
        Write("_Tenants/beta/_Layouts/_Frame.cshtml", "<main>beta-layout @RenderBody()</main>");
        Write("_Tenants/beta/_Partials/_Foot.cshtml", "<i>beta-foot</i>");
        Write("logo.png", [1]);
        Write("_Tenants/acme/logo.png", [2]);
        Write("_Tenants/acme/secret.css", "acme");
    }

    [Fact]
    public async Task Each_tenant_gets_its_own_files_and_the_shared_ones_otherwise()
    {
        var none = await Engine.RenderHtmlAsync("Bill/Bill.cshtml");
        var acme = await Engine.RenderHtmlAsync("Bill/Bill.cshtml", null, Tenant("acme"));
        var beta = await Engine.RenderHtmlAsync("Bill/Bill.cshtml", null, Tenant("beta"));
        var unknown = await Engine.RenderHtmlAsync("Bill/Bill.cshtml", null, Tenant("nobody"));
        var noneAgain = await Engine.RenderHtmlAsync("Bill/Bill.cshtml");

        Assert.Equal("<main>shared-layout <p>shared-bill</p><i>shared-foot</i></main>", none);
        Assert.Equal("<main>shared-layout <p>acme-bill</p><i>shared-foot</i></main>", acme);
        Assert.Equal("<main>beta-layout <p>shared-bill</p><i>beta-foot</i></main>", beta);
        Assert.Equal(none, unknown);
        Assert.Equal(none, noneAgain);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../acme")]
    [InlineData("acme/../beta")]
    [InlineData("acme\n")]
    [InlineData("a b")]
    [InlineData("-x")]
    [InlineData("C:")]
    public async Task A_tenant_key_cannot_name_another_folder(string key)
    {
        await Assert.ThrowsAsync<ReportPathException>(() => Engine.RenderHtmlAsync("Bill/Bill.cshtml", null, Tenant(key)));
        Assert.Null(Assets.Find("logo.png", key));
    }

    [Theory]
    [InlineData("_Tenants/acme/Bill/Bill.cshtml")]
    [InlineData("_tenants/acme/Bill/Bill.cshtml")]
    [InlineData("Bill/../_Tenants/acme/Bill/Bill.cshtml")]
    public async Task A_tenant_template_cannot_be_asked_for_by_path(string path)
    {
        await Assert.ThrowsAsync<ReportPathException>(() => Engine.RenderHtmlAsync(path));
        await Assert.ThrowsAsync<ReportPathException>(() => Engine.RenderHtmlAsync(path, null, Tenant("beta")));
    }

    [Fact]
    public void Assets_follow_the_tenant_and_never_cross_to_another()
    {
        Assert.Equal([1], File.ReadAllBytes(Assets.Find("logo.png")!.FullPath));
        Assert.Equal([2], File.ReadAllBytes(Assets.Find("logo.png", "acme")!.FullPath));
        Assert.Equal([1], File.ReadAllBytes(Assets.Find("logo.png", "beta")!.FullPath));

        Assert.NotNull(Assets.Find("secret.css", "acme"));
        Assert.Null(Assets.Find("secret.css", "beta"));
        Assert.Null(Assets.Find("_Tenants/acme/secret.css"));
        Assert.Null(Assets.Find("_Tenants/acme/secret.css", "beta"));
        Assert.Null(Assets.Find("_TENANTS/acme/secret.css", "beta"));
        Assert.Null(Assets.Find("Bill/../_Tenants/acme/secret.css", "beta"));
    }

    [Fact]
    public void Tenant_folders_are_not_listed_as_reports() =>
        Assert.Equal(["Bill/Bill.cshtml"], Catalog.GetReports().Select(r => r.RelativePath));
}

public sealed class WatermarkAndHelperTests : AuthoringFixture
{
    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        Write("Page.cshtml", "<html><body><p>content</p></body></html>");
        Write("_Assets/logo.png", Convert.FromBase64String(Png));
        Write("_Tenants/acme/_Assets/logo.png", [9, 9]);
        Write("Image.cshtml", "<img src=\"@Report.ImageBase64(\"_Assets/logo.png\")\">");
        Write("Template.cshtml", "<img src=\"@Report.ImageBase64(\"Page.cshtml\")\">");
        Write("Qr.cshtml", "@Report.QrCode(\"https://example.com/?a=1&b=<2>\", size: 90)");
    }

    [Fact]
    public async Task A_watermark_is_added_inside_the_body_and_encoded()
    {
        var html = await Engine.RenderHtmlAsync("Page.cshtml", null, new RenderOptions { Watermark = "<VOID>" });

        Assert.Contains("data-reportforge-watermark", html);
        Assert.Contains("&lt;VOID&gt;</div>", html);
        Assert.EndsWith("</div></body></html>", html);
        Assert.DoesNotContain("watermark", await Engine.RenderHtmlAsync("Page.cshtml"));
    }

    [Fact]
    public async Task Images_become_data_addresses_and_follow_the_tenant()
    {
        var shared = await Engine.RenderHtmlAsync("Image.cshtml");
        var acme = await Engine.RenderHtmlAsync("Image.cshtml", null, new RenderOptions { Tenant = "acme" });

        // Razor encodes '+' in attributes.
        Assert.Equal($"<img src=\"data:image/png;base64,{Png}\">", System.Net.WebUtility.HtmlDecode(shared));
        Assert.Equal("<img src=\"data:image/png;base64,CQk=\">", System.Net.WebUtility.HtmlDecode(acme));
    }

    [Fact]
    public async Task Only_images_can_be_embedded()
    {
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => Engine.RenderHtmlAsync("Template.cshtml"));

        Assert.Contains("No image 'Page.cshtml'", ex.ToString());
    }

    [Fact]
    public async Task A_qr_code_is_inline_svg_that_does_not_contain_the_text_as_markup()
    {
        var html = await Engine.RenderHtmlAsync("Qr.cshtml");

        Assert.StartsWith("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"90\" height=\"90\" viewBox=\"0 0 ", html);
        Assert.EndsWith("</svg>", html);
        Assert.DoesNotContain("example.com", html);
    }
}

public sealed class InliningTests : AuthoringFixture
{
    protected override void Configure(ReportForgeOptions options) => options.InlineLocalAssets = true;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        Write("_Assets/base.css", "@import \"extra.css\";\nbody { background: url('../dot.png') }");
        Write("_Assets/extra.css", ".extra { color: red } /* </style><script>x</script> */");
        Write("dot.png", [7]);
        Write("secret.txt", "secret");
        Write("Sub/own.css", "p { color: blue }");
        Write("Sub/Report.cshtml", """
            <html><head>
            <link rel="stylesheet" href="/_Assets/base.css" media="print">
            <link href='own.css' rel='stylesheet'>
            <link rel="icon" href="/dot.png">
            <style>.a { background: url(../dot.png) }</style>
            </head><body style="background-image: url('/dot.png')">
            <img src="../dot.png"><img src="https://example.com/x.png"><img src="//example.com/y.png">
            <img src="../secret.txt"><img src="missing.png"><img src="data:image/gif;base64,AAAA">
            </body></html>
            """);
    }

    [Fact]
    public async Task Local_files_are_put_inside_the_document_and_nothing_else_is_touched()
    {
        var html = await Engine.RenderHtmlAsync("Sub/Report.cshtml");
        const string dot = "data:image/png;base64,Bw==";

        Assert.Contains("<style media=\"print\">.extra { color: red }", html);
        Assert.Contains($"body {{ background: url({dot}) }}", html);
        Assert.Contains("<style>p { color: blue }</style>", html);
        Assert.Contains($".a {{ background: url({dot}) }}", html);
        Assert.Contains($"url({dot})", System.Net.WebUtility.HtmlDecode(html[html.IndexOf("<body", StringComparison.Ordinal)..]));
        Assert.Contains($"<img src=\"{dot}\">", html);
        // A stylesheet cannot end its own style element.
        Assert.DoesNotContain("</style><script>", html);
        // Left as written.
        foreach (var untouched in new[]
        {
            "<link rel=\"icon\" href=\"/dot.png\">", "https://example.com/x.png", "//example.com/y.png",
            "../secret.txt", "missing.png", "data:image/gif;base64,AAAA",
        })
            Assert.Contains(untouched, html);
        Assert.DoesNotContain("c2VjcmV0", html); // "secret" in Base64
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("'")]
    public async Task Data_cannot_break_out_of_an_inlined_address(string quote)
    {
        Write("Logo.cshtml", $"<img src={quote}@Model.logo{quote}>");
        var logo = $"/dot.png#{quote} onerror={quote}alert(1)";

        var html = await Engine.RenderHtmlAsync("Logo.cshtml", new { logo });

        Assert.Contains("data:image/png;base64,", html);
        Assert.DoesNotContain($"{quote} onerror={quote}", html);
        // The fragment is still there, still encoded.
        Assert.Contains($"#{System.Net.WebUtility.HtmlEncode(quote)} onerror=", html);
    }

    [Fact]
    public async Task One_render_can_turn_inlining_off()
    {
        var html = await Engine.RenderHtmlAsync("Sub/Report.cshtml", null, new RenderOptions { InlineLocalAssets = false });

        Assert.Contains("href='own.css'", html);
    }
}

public sealed class OnDemandReloadTests : AuthoringFixture
{
    protected override void Configure(ReportForgeOptions options) => options.ReloadMode = TemplateReloadMode.OnDemand;

    [Fact]
    public async Task Changes_take_effect_at_the_next_render_without_a_watcher()
    {
        Write("Page.cshtml", "@{ Layout = \"_Frame\"; }one");
        Write("_Layouts/_Frame.cshtml", "[@RenderBody()]");
        Assert.Equal("[one]", await Engine.RenderHtmlAsync("Page.cshtml"));

        Write("Page.cshtml", "@{ Layout = \"_Frame\"; }two-changed");
        Assert.Equal("[two-changed]", await Engine.RenderHtmlAsync("Page.cshtml"));

        Write("_Layouts/_Frame.cshtml", "<<<@RenderBody()>>>");
        Assert.Equal("<<<two-changed>>>", await Engine.RenderHtmlAsync("Page.cshtml"));

        // A tenant file added later is picked up too.
        Assert.Equal("<<<two-changed>>>", await Engine.RenderHtmlAsync("Page.cshtml", null, new RenderOptions { Tenant = "late" }));
        Write("_Tenants/late/_Layouts/_Frame.cshtml", "late:@RenderBody()");
        Assert.Equal("late:two-changed", await Engine.RenderHtmlAsync("Page.cshtml", null, new RenderOptions { Tenant = "late" }));
    }
}
