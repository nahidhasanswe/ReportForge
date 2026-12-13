namespace AspNet.Core.ReportForge.Excel;

/// <summary>Associates a template with the .NET type its JSON is read into.</summary>
internal sealed record ExcelModelRegistration(string Path, Type ModelType);

/// <summary>The types registered with <c>AddExcelReport&lt;TModel&gt;</c>, found by template path.</summary>
internal sealed class ExcelModelRegistry
{
    private readonly Dictionary<string, Type> _types = new(StringComparer.OrdinalIgnoreCase);

    public ExcelModelRegistry(IEnumerable<ExcelModelRegistration> registrations)
    {
        foreach (var registration in registrations)
        {
            var key = Normalize(registration.Path);
            if (_types.TryGetValue(key, out var existing) && existing != registration.ModelType)
                throw new InvalidOperationException(
                    $"The Excel report '{registration.Path}' is registered with two model types: {existing.FullName} and {registration.ModelType.FullName}.");
            _types[key] = registration.ModelType;
        }
    }

    public static string Normalize(string path)
    {
        var text = path.Trim().Replace('\\', '/');
        while (text.StartsWith("./", StringComparison.Ordinal)) text = text[2..];
        return text.TrimStart('/');
    }

    public bool TryGet(string path, out Type type) => _types.TryGetValue(Normalize(path), out type!);
}
