using System.Collections;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Html;
using QRCoder;
using AspNet.Core.ReportForge.Rendering;

namespace AspNet.Core.ReportForge;

/// <summary>
/// Helpers for templates and components. Add <c>@inject AspNet.Core.ReportForge.ReportRazorHelper Report</c> to the reports
/// folder's <c>_ViewImports.cshtml</c>, or to a component's <c>_Imports.razor</c>.
/// </summary>
public sealed class ReportRazorHelper
{
    private readonly IReportAssetProvider _assets;
    private readonly ReportRenderContext _context;

    internal ReportRazorHelper(IReportAssetProvider assets, ReportRenderContext context) =>
        (_assets, _context) = (assets, context);

    /// <summary>
    /// Creates a helper outside of a render, for a unit test of a template's code or of a component that has the helper
    /// injected (<c>Services.AddSingleton(ReportRazorHelper.Create(...))</c> in a bUnit test, for example).
    /// </summary>
    /// <param name="assets">Where images are looked up; a fake in a test.</param>
    /// <param name="tenant">The tenant to behave as, or null.</param>
    public static ReportRazorHelper Create(IReportAssetProvider assets, string? tenant = null)
    {
        ArgumentNullException.ThrowIfNull(assets);
        return new ReportRazorHelper(assets, new ReportRenderContext { Tenant = tenant });
    }

    /// <summary>The tenant being rendered for, if any.</summary>
    public string? Tenant => _context.Tenant;

    /// <summary>
    /// An image as a <c>data:</c> address, for <c>&lt;img src="@Report.ImageBase64("_Assets/logo.png")"&gt;</c>.
    /// The path starts at the reports directory; a tenant's own file is used if it has one.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no such image.</exception>
    public string ImageBase64(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var asset = _assets.Find(path.TrimStart('/'), Tenant);
        if (asset is null || !asset.ContentType.StartsWith("image/", StringComparison.Ordinal))
            throw new InvalidOperationException($"No image '{path}' in the reports directory.");
        return $"data:{asset.ContentType};base64,{Convert.ToBase64String(File.ReadAllBytes(asset.FullPath))}";
    }

    /// <summary>A QR code as inline SVG, including the white margin scanners need. For <c>.cshtml</c>.</summary>
    /// <param name="text">What the code holds.</param>
    /// <param name="size">Width and height in CSS pixels.</param>
    public IHtmlContent QrCode(string text, int size = 110) => new HtmlString(QrSvg(text, size));

    /// <summary>The same as <see cref="QrCode"/>, for <c>.razor</c> components.</summary>
    public MarkupString QrCodeMarkup(string text, int size = 110) => new(QrSvg(text, size));

    private static string QrSvg(string text, int size)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        List<BitArray> modules = data.ModuleMatrix;

        var path = new StringBuilder();
        for (var y = 0; y < modules.Count; y++)
        {
            for (var x = 0; x < modules[y].Length; x++)
            {
                if (!modules[y][x]) continue;
                var start = x;
                while (x + 1 < modules[y].Length && modules[y][x + 1]) x++;
                path.Append(CultureInfo.InvariantCulture, $"M{start} {y}h{x - start + 1}v1h-{x - start + 1}z");
            }
        }

        var count = modules.Count;
        return string.Create(CultureInfo.InvariantCulture,
            $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{size}\" height=\"{size}\" viewBox=\"0 0 {count} {count}\" " +
            $"shape-rendering=\"crispEdges\" role=\"img\" aria-label=\"QR code\"><path fill=\"#fff\" d=\"M0 0h{count}v{count}H0z\"/>" +
            $"<path fill=\"#000\" d=\"{path}\"/></svg>");
    }
}
