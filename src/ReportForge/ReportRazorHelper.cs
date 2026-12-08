using System.Collections;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using QRCoder;
using ReportForge.Compilation;

namespace ReportForge;

/// <summary>
/// Helpers for templates. Add <c>@inject ReportForge.ReportRazorHelper Report</c> to the reports folder's
/// <c>_ViewImports.cshtml</c>.
/// </summary>
public sealed class ReportRazorHelper(IReportAssetProvider assets) : IViewContextAware
{
    private string? _tenant;

    /// <summary>Called by Razor.</summary>
    public void Contextualize(ViewContext viewContext)
    {
        ArgumentNullException.ThrowIfNull(viewContext);
        _tenant = viewContext.HttpContext.Items[ReportViewLocationExpander.TenantKey] as string;
    }

    /// <summary>
    /// An image as a <c>data:</c> address, for <c>&lt;img src="@Report.ImageBase64("_Assets/logo.png")"&gt;</c>.
    /// The path starts at the reports directory; a tenant's own file is used if it has one.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no such image.</exception>
    public string ImageBase64(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var asset = assets.Find(path.TrimStart('/'), _tenant);
        if (asset is null || !asset.ContentType.StartsWith("image/", StringComparison.Ordinal))
            throw new InvalidOperationException($"No image '{path}' in the reports directory.");
        return $"data:{asset.ContentType};base64,{Convert.ToBase64String(File.ReadAllBytes(asset.FullPath))}";
    }

    /// <summary>A QR code as inline SVG, including the white margin scanners need.</summary>
    /// <param name="text">What the code holds.</param>
    /// <param name="size">Width and height in CSS pixels.</param>
    public IHtmlContent QrCode(string text, int size = 110)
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
        return new HtmlString(string.Create(CultureInfo.InvariantCulture,
            $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{size}\" height=\"{size}\" viewBox=\"0 0 {count} {count}\" " +
            $"shape-rendering=\"crispEdges\" role=\"img\" aria-label=\"QR code\"><path fill=\"#fff\" d=\"M0 0h{count}v{count}H0z\"/>" +
            $"<path fill=\"#000\" d=\"{path}\"/></svg>"));
    }
}
