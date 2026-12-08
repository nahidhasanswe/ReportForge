using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace AspNet.Core.ReportForge.Data;

/// <summary>JSON that keeps text in every language readable; characters unsafe in HTML stay escaped.</summary>
internal static class ReadableJson
{
    public static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
    public static readonly JsonSerializerOptions Indented = new(Compact) { WriteIndented = true };
}
