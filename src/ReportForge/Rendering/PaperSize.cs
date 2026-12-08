using System.Globalization;

namespace AspNet.Core.ReportForge.Rendering;

/// <summary>Paper formats and CSS lengths in inches, the same for every PDF converter.</summary>
internal static class PaperSize
{
    private static readonly Dictionary<string, (double Width, double Height)> Formats =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Letter"] = (8.5, 11), ["Legal"] = (8.5, 14), ["Tabloid"] = (11, 17), ["Ledger"] = (17, 11),
            ["A0"] = (33.1, 46.8), ["A1"] = (23.4, 33.1), ["A2"] = (16.54, 23.4), ["A3"] = (11.7, 16.54),
            ["A4"] = (8.27, 11.7), ["A5"] = (5.83, 8.27), ["A6"] = (4.13, 5.83),
        };

    public static (double Width, double Height) Of(string format) => Formats.TryGetValue(format, out var paper)
        ? paper
        : throw new ReportPdfException($"Unknown paper format '{format}'. Use one of: {string.Join(", ", Formats.Keys)}.");

    /// <summary>A CSS length in px, in, cm or mm (a bare number means px), as inches.</summary>
    public static double Inches(string? length)
    {
        if (string.IsNullOrWhiteSpace(length)) return 0;
        var text = length.Trim();
        var pixelsPerUnit = text.Length > 2 ? text[^2..].ToLowerInvariant() switch
        {
            "px" => 1, "in" => 96, "cm" => 37.8, "mm" => 3.78, _ => 0,
        } : 0;
        var number = pixelsPerUnit == 0 ? text : text[..^2];
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
            throw new ReportPdfException($"'{length}' is not a length. Use for example 15mm, 1.5cm, 0.5in or 40px.");
        return value * (pixelsPerUnit == 0 ? 1 : pixelsPerUnit) / 96;
    }
}
