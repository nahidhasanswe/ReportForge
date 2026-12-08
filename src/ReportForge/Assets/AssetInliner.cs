using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace AspNet.Core.ReportForge.Assets;

/// <summary>
/// Replaces references to local files with their content. Handles stylesheet links, <c>src</c> of images and
/// sources, SVG <c>image</c>, and <c>url()</c> and <c>@import</c> in CSS. Scripts are left alone unless files are
/// referred to instead of embedded. Other sites are never touched.
/// </summary>
internal sealed partial class AssetInliner(IReportAssetProvider assets, ILogger<AssetInliner> logger)
{
    private const int MaxImportDepth = 8;

    /// <param name="html">The document.</param>
    /// <param name="reportPath">Relative references start at this report's folder.</param>
    /// <param name="tenant">Whose files to use.</param>
    /// <param name="reference">
    /// When given, local files are not embedded: each reference is replaced by what this returns, and scripts are
    /// included. Stylesheets are still put inside the document.
    /// </param>
    public string Inline(string html, string reportPath, string? tenant, Func<ReportAsset, string>? reference = null)
    {
        var folder = reportPath[..(reportPath.LastIndexOf('/') + 1)];

        html = StyleBlock().Replace(html, m =>
            m.Groups["open"].Value + Css(m.Groups["css"].Value, folder, tenant, 0, reference) + m.Groups["close"].Value);
        html = StyleAttribute().Replace(html, m =>
        {
            var css = WebUtility.HtmlDecode(m.Groups["css"].Value);
            if (!css.Contains("url(", StringComparison.OrdinalIgnoreCase)) return m.Value;
            return $"{m.Groups["start"].Value}\"{WebUtility.HtmlEncode(Css(css, folder, tenant, 0, reference))}\"";
        });
        string Source(Match m) =>
            Address(WebUtility.HtmlDecode(m.Groups["url"].Value), folder, tenant, reference) is { } address
                // Encoded again: the address ends with the fragment of the original, which may hold data.
                ? m.Groups["start"].Value + WebUtility.HtmlEncode(address) + m.Groups["end"].Value
                : m.Value;
        html = SourceAttribute().Replace(html, Source);
        if (reference is not null) html = ScriptSource().Replace(html, Source);
        // Last, so that the CSS brought in here is not processed a second time.
        return LinkTag().Replace(html, m => Stylesheet(m.Value, folder, tenant, reference) ?? m.Value);
    }

    private string? Stylesheet(string tag, string folder, string? tenant, Func<ReportAsset, string>? reference)
    {
        var attributes = Attribute().Matches(tag).ToDictionary(
            a => a.Groups["name"].Value.ToLowerInvariant(),
            a => WebUtility.HtmlDecode(a.Groups["value"].Value),
            StringComparer.Ordinal);
        if (!attributes.TryGetValue("rel", out var rel) || !rel.Equals("stylesheet", StringComparison.OrdinalIgnoreCase) ||
            !attributes.TryGetValue("href", out var href) || Load(href, folder, tenant) is not var (path, asset))
            return null;

        var css = Css(File.ReadAllText(asset.FullPath), path[..(path.LastIndexOf('/') + 1)], tenant, 0, reference);
        var media = attributes.TryGetValue("media", out var value) ? $" media=\"{WebUtility.HtmlEncode(value)}\"" : "";
        return $"<style{media}>{css.Replace("</", "<\\/")}</style>";
    }

    private string Css(string css, string folder, string? tenant, int depth, Func<ReportAsset, string>? reference)
    {
        css = Import().Replace(css, m =>
        {
            if (depth >= MaxImportDepth || Load(m.Groups["url"].Value, folder, tenant) is not var (path, asset)) return m.Value;
            var imported = Css(File.ReadAllText(asset.FullPath), path[..(path.LastIndexOf('/') + 1)], tenant, depth + 1, reference);
            var media = m.Groups["media"].Value.Trim();
            return media.Length == 0 ? imported : $"@media {media} {{\n{imported}\n}}";
        });
        return Url().Replace(css, m =>
            Address(m.Groups["url"].Value, folder, tenant, reference) is { } address ? $"url({address})" : m.Value);
    }

    private string? Address(string url, string folder, string? tenant, Func<ReportAsset, string>? reference)
    {
        if (Load(url, folder, tenant) is not var (_, asset)) return null;
        var data = reference?.Invoke(asset) ?? DataUri(asset);
        // Keeps the SVG sprite or view part of the address.
        var hash = url.IndexOf('#');
        return hash < 0 ? data : data + url[hash..];
    }

    private static string DataUri(ReportAsset asset) =>
        $"data:{asset.ContentType.Split(';')[0]};base64,{Convert.ToBase64String(File.ReadAllBytes(asset.FullPath))}";

    /// <summary>Finds a local reference the way the browser would resolve it. Null if it is not one.</summary>
    private (string Path, ReportAsset Asset)? Load(string url, string folder, string? tenant)
    {
        url = url.Trim();
        if (url.Length == 0 || url[0] == '#' || url.StartsWith("//", StringComparison.Ordinal) || Scheme().IsMatch(url))
            return null;

        var origin = new Uri("http://reports.invalid/");
        var @base = new Uri(origin, string.Join('/', folder.Split('/').Select(Uri.EscapeDataString)));
        if (!Uri.TryCreate(@base, url, out var absolute) || absolute.Host != origin.Host) return null;

        var path = Uri.UnescapeDataString(absolute.AbsolutePath.TrimStart('/'));
        if (assets.Find(path, tenant) is { } asset) return (path, asset);

        logger.LogWarning("Asset {Path} was not inlined: not found or not allowed.", path);
        return null;
    }

    [GeneratedRegex(@"(?<open><style\b[^>]*>)(?<css>.*?)(?<close></style>)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex StyleBlock();

    [GeneratedRegex(@"(?<start><[a-z][^<>]*?\sstyle\s*=\s*)(?<q>[""'])(?<css>.*?)\k<q>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex StyleAttribute();

    [GeneratedRegex(@"(?<start><(?:img|source|input|image)\b[^>]*?\s(?:src|href|xlink:href)\s*=\s*(?<q>[""']))(?<url>[^""'<>]+)(?<end>\k<q>)",
        RegexOptions.IgnoreCase)]
    private static partial Regex SourceAttribute();

    [GeneratedRegex(@"(?<start><script\b[^>]*?\ssrc\s*=\s*(?<q>[""']))(?<url>[^""'<>]+)(?<end>\k<q>)", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptSource();

    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LinkTag();

    [GeneratedRegex(@"(?<name>[a-z-]+)\s*=\s*(?<q>[""'])(?<value>.*?)\k<q>", RegexOptions.IgnoreCase)]
    private static partial Regex Attribute();

    [GeneratedRegex(@"@import\s+(?:url\(\s*)?[""']?(?<url>[^""')\s;]+)[""']?\s*\)?(?<media>[^;]*);", RegexOptions.IgnoreCase)]
    private static partial Regex Import();

    [GeneratedRegex(@"url\(\s*(?<q>[""']?)(?<url>[^""')]+)\k<q>\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    [GeneratedRegex(@"^[a-z][a-z0-9+.-]*:", RegexOptions.IgnoreCase)]
    private static partial Regex Scheme();
}
