using System.Text.Json;

namespace AspNet.Core.ReportForge;

/// <summary>A report's <c>{name}.sp.json</c>: which procedure feeds it and what that returns.</summary>
/// <param name="Name">The procedure.</param>
/// <param name="ResultSets">Its result sets in order; empty for a single unnamed one.</param>
/// <param name="SampleParameters">Example values for previews only.</param>
public sealed record ReportProcedure(string Name, IReadOnlyList<ResultSet> ResultSets, JsonElement? SampleParameters)
{
    // A dot in a folder name, as in "v1.2/Invoice", is not an extension.
    internal static bool HasExtension(string reportPath) => reportPath.LastIndexOf('.') > reportPath.LastIndexOf('/');

    internal static string PathOf(string reportPath) => reportPath[..reportPath.LastIndexOf('.')] + ".sp.json";

    internal static ReportProcedure Parse(string json, string fileName)
    {
        try
        {
            using var document = JsonDocument.Parse(json,
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = document.RootElement;

            var procedure = root.TryGetProperty("storedProcedure", out var value) ? value.GetString() : null;
            if (string.IsNullOrWhiteSpace(procedure))
                throw new ReportDataException($"{fileName}: \"storedProcedure\" is missing.");

            JsonElement? parameters = root.TryGetProperty("parameters", out var sample) ? sample.Clone() : null;
            var sets = root.TryGetProperty("resultSets", out var declared)
                ? declared.EnumerateArray().Select(item =>
                {
                    var name = item.GetProperty("name").GetString() ?? "";
                    return item.TryGetProperty("singleRow", out var single) && single.GetBoolean()
                        ? ResultSet.Single(name)
                        : ResultSet.List(name);
                }).ToList()
                : [];

            return new ReportProcedure(procedure, sets, parameters);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            throw new ReportDataException($"{fileName} is not a valid procedure description: {ex.Message}", ex);
        }
    }
}
