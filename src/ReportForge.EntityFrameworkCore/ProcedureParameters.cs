using System.Collections;
using System.Data;
using System.Data.Common;
using System.Reflection;
using System.Text.Json;

namespace AspNet.Core.ReportForge.Data;

/// <summary>Turns the caller's parameter object, or JSON from a preview, into command parameters.</summary>
internal static class ProcedureParameters
{
    public static void Add(DbCommand command, object? parameters)
    {
        if (parameters is null) return;

        var values = parameters switch
        {
            IEnumerable<KeyValuePair<string, object?>> dictionary => dictionary,
            JsonElement json => FromJson(json),
            IDictionary dictionary => Entries(dictionary),
            // Any other collection of name and value pairs, such as an IReadOnlyDictionary<string, int>.
            IEnumerable pairs when IsNamedPairs(parameters.GetType()) => NamedPairs(pairs),
            // Its properties, such as Count, are not parameters.
            string or ValueType or IEnumerable => throw new ArgumentException(
                "Pass parameters as an object with a property for each, or as a dictionary.", nameof(parameters)),
            _ => parameters.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(p => p.GetIndexParameters().Length == 0)
                .Select(p => KeyValuePair.Create(p.Name, p.GetValue(parameters))),
        };

        foreach (var (name, value) in values)
        {
            if (value is DbParameter ready)
            {
                command.Parameters.Add(ready);
                continue;
            }
            var parameter = command.CreateParameter();
            parameter.ParameterName = name.StartsWith('@') ? name : "@" + name;
            parameter.Value = (value is JsonElement element ? Scalar(name, element) : value) ?? DBNull.Value;
            // SqlClient would send "datetime", which rounds to 3 ms and starts in 1753. Other providers choose well
            // themselves, and some would take DateTime2 to mean something else.
            if (parameter.Value is DateTime && parameter.GetType().Name == "SqlParameter") parameter.DbType = DbType.DateTime2;
            command.Parameters.Add(parameter);
        }
    }

    private static bool IsNamedPairs(Type type) => type.GetInterfaces().Any(i =>
        i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>)
        && i.GetGenericArguments()[0] is { IsGenericType: true } pair
        && pair.GetGenericTypeDefinition() == typeof(KeyValuePair<,>) && pair.GetGenericArguments()[0] == typeof(string));

    private static IEnumerable<KeyValuePair<string, object?>> NamedPairs(IEnumerable pairs)
    {
        foreach (var pair in pairs)
        {
            var type = pair.GetType();
            yield return KeyValuePair.Create((string)type.GetProperty("Key")!.GetValue(pair)!, type.GetProperty("Value")!.GetValue(pair));
        }
    }

    private static IEnumerable<KeyValuePair<string, object?>> Entries(IDictionary dictionary)
    {
        foreach (DictionaryEntry entry in dictionary)
            yield return entry.Key is string name
                ? KeyValuePair.Create(name, entry.Value)
                : throw new ArgumentException("A dictionary of parameters must have their names as keys.");
    }

    /// <summary>A JSON object of scalar values.</summary>
    public static Dictionary<string, object?> FromJson(JsonElement json) => json.ValueKind == JsonValueKind.Object
        ? json.EnumerateObject().ToDictionary(p => p.Name, p => Scalar(p.Name, p.Value))
        : throw new ReportDataException("Procedure parameters must be a JSON object.");

    private static object? Scalar(string name, JsonElement value) => value.ValueKind switch
    {
        // Text is left as text; the database converts it to dates, identifiers and so on.
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number when value.TryGetInt32(out var i) => i,
        JsonValueKind.Number when value.TryGetInt64(out var l) => l,
        JsonValueKind.Number when value.TryGetDecimal(out var d) => d,
        // Beyond what decimal holds (about 7.9e28), such as 1e30. No SQL type takes it either.
        JsonValueKind.Number => throw new ReportDataException(
            $"Parameter '{name}' is a number too large to pass to a procedure: {value.GetRawText()}."),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => null,
        _ => throw new ReportDataException($"Parameter '{name}' must be a single value, not a list or an object."),
    };
}
