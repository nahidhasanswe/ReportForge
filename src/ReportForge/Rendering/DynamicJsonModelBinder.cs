using System.Collections;
using System.Dynamic;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace AspNet.Core.ReportForge.Rendering;

/// <summary>Produces the object a template's <c>Model</c> will be.</summary>
internal static class DynamicJsonModelBinder
{
    private const int MaxDepth = 64;

    private static readonly JsonSerializerOptions SerializerOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    // For data nobody typed by hand: a column that does not match must not become a zero on the document.
    private static readonly JsonSerializerOptions CompleteDataOptions = new(SerializerOptions)
    {
        IncludeFields = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { RequireValues } },
    };

    /// <summary>
    /// What needs a column: a constructor parameter that has no default and cannot be null, and a settable property or
    /// field of a value type that cannot be null. Anything nullable may be left out.
    /// </summary>
    private static void RequireValues(JsonTypeInfo type)
    {
        if (type.Kind != JsonTypeInfoKind.Object) return;
        foreach (var property in type.Properties)
        {
            if (property.AssociatedParameter is { } parameter)
            {
                property.IsRequired = !parameter.HasDefaultValue && !parameter.IsNullable;
                continue;
            }
            // A private setter is still the way the value is meant to get in.
            if (property.Set is null && property.Get is not null && property.AttributeProvider is PropertyInfo declared
                && declared.DeclaringType!.GetProperty(declared.Name,
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)?.GetSetMethod(nonPublic: true) is { } setter)
            {
                property.Set = (target, value) => setter.Invoke(target, [value]);
            }
            property.IsRequired = property.Set is not null && property.PropertyType.IsValueType
                && Nullable.GetUnderlyingType(property.PropertyType) is null;
        }
        RefuseEmptyStructs(type);
    }

    // A struct is made without its constructor unless that is marked, so what only the constructor sets stays zero.
    private static void RefuseEmptyStructs(JsonTypeInfo type)
    {
        if (!type.Type.IsValueType) return;
        var constructors = type.Type.GetConstructors();
        if (constructors.Any(c => c.IsDefined(typeof(JsonConstructorAttribute)))) return;

        var lost = constructors.SelectMany(c => c.GetParameters())
            .FirstOrDefault(parameter => !type.Properties.Any(property => property.Set is not null
                && property.Name.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase)));
        if (lost is not null)
            throw new NotSupportedException(
                $"Mark the constructor of {type.Type.FullName} with [JsonConstructor], or '{lost.Name}' cannot be set.");
    }

    /// <summary>Templates without <c>@model</c> compile to <c>object</c> and get an ExpandoObject.</summary>
    public static object? FromJson(Type modelType, string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            if (modelType != typeof(object)) return JsonSerializer.Deserialize(json, modelType, SerializerOptions);

            using var document = JsonDocument.Parse(json);
            return ToDynamic(document.RootElement);
        }
        catch (JsonException ex)
        {
            // JsonException positions are zero based.
            throw new ReportModelException(
                $"Invalid JSON for the report model at line {ex.LineNumber + 1}, position {ex.BytePositionInLine + 1}: {ex.Message}", ex);
        }
        catch (NotSupportedException ex)
        {
            throw new ReportModelException($"JSON cannot be converted to {modelType.FullName}: {ex.Message}", ex);
        }
    }

    public static object? FromObject(Type modelType, object? model)
    {
        if (modelType == typeof(object)) return MakeVisible(model, 0);

        if (model is null)
        {
            if (modelType.IsValueType && Nullable.GetUnderlyingType(modelType) is null)
                throw new ReportModelException($"The report requires a model of type {modelType.FullName}.");
            return null;
        }

        // Data built at run time, such as stored procedure results, fills a typed model by property name.
        if (model is ExpandoObject && !modelType.IsInstanceOfType(model))
            return FromData(modelType, model);

        return modelType.IsInstanceOfType(model)
            ? model
            : throw new ReportModelException(
                $"The report expects a model of type {modelType.FullName} but received {model.GetType().FullName}.");
    }

    private static object? FromData(Type modelType, object model)
    {
        try
        {
            return JsonSerializer.Deserialize(
                JsonSerializer.SerializeToUtf8Bytes(model, SerializerOptions), modelType, CompleteDataOptions);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            throw new ReportModelException($"The data does not fill {modelType.FullName}: {ex.Message}", ex);
        }
    }

    private static object? ToDynamic(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                IDictionary<string, object?> expando = new ExpandoObject();
                foreach (var property in element.EnumerateObject()) expando[property.Name] = ToDynamic(property.Value);
                return expando;
            case JsonValueKind.Array:
                return element.EnumerateArray().Select(ToDynamic).ToList();
            case JsonValueKind.String:
                return element.GetString();
            case JsonValueKind.Number:
                if (element.TryGetInt32(out var i)) return i;
                if (element.TryGetInt64(out var l)) return l;
                // decimal keeps money values exact; double covers values out of its range.
                return element.TryGetDecimal(out var m) ? m : element.GetDouble();
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            default:
                return null;
        }
    }

    /// <summary>
    /// A compiled template lives in another assembly, so <c>dynamic</c> cannot read anonymous or internal
    /// types. Copy those into ExpandoObjects, keeping the original value types.
    /// </summary>
    private static object? MakeVisible(object? value, int depth)
    {
        if (value is null || value.GetType().IsVisible) return value;
        if (depth > MaxDepth) throw new ReportModelException("The model is nested too deeply or refers to itself.");

        if (value is IEnumerable items)
            return items.Cast<object?>().Select(item => MakeVisible(item, depth + 1)).ToList();

        var type = value.GetType();
        if (type.IsEnum) return value.ToString();

        IDictionary<string, object?> expando = new ExpandoObject();
        foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            if (property.GetIndexParameters().Length == 0)
                expando[property.Name] = MakeVisible(property.GetValue(value), depth + 1);
        return expando;
    }
}
