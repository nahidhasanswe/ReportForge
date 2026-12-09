using System.Collections;
using System.Dynamic;
using System.Globalization;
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
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(), new WallClockDateTimeConverter() } };

    // For data nobody typed by hand: a column that does not match must not become a zero on the document.
    private static readonly JsonSerializerOptions CompleteDataOptions = new(SerializerOptions)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { RequireValues } },
    };

    // As above, and a member the model does not have is an error too: catches a misspelt optional column.
    private static readonly JsonSerializerOptions ExactDataOptions = new(CompleteDataOptions)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>
    /// Reads a date and time as written. The default reader turns a value with an offset into server-local time, so
    /// <c>23:30-05:00</c> would print as another hour, or another day, depending on where the server runs. A value
    /// ending in <c>Z</c> stays UTC; any other keeps the clock time given and has no kind. Prefer
    /// <see cref="DateTimeOffset"/> in models when the offset matters.
    /// </summary>
    private sealed class WallClockDateTimeConverter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            // The reader's own check keeps to ISO 8601, so that a text such as 03/05/2024 is never guessed at.
            if (reader.TokenType != JsonTokenType.String || !reader.TryGetDateTime(out _))
                throw new JsonException("The value is not a date and time in ISO 8601 form, such as 2024-03-05T23:30:00.");
            var text = reader.GetString()!;
            if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
                throw new JsonException($"'{text}' is not a date and time.");
            return text.EndsWith('Z') || text.EndsWith('z')
                ? parsed.UtcDateTime
                : DateTime.SpecifyKind(parsed.DateTime, DateTimeKind.Unspecified);
        }

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }

    /// <summary>
    /// Adds to what the type already requires (<c>required</c>, <c>[JsonRequired]</c>), never takes away: a constructor
    /// parameter that has no default and may not be null needs a column, and so does a public settable property of a
    /// value type that may not be null. Whatever is not filled by name anyway, such as private setters, fields and
    /// computed values, is left to the type.
    /// </summary>
    private static void RequireValues(JsonTypeInfo type)
    {
        if (type.Kind != JsonTypeInfoKind.Object) return;
        // Built in and filled by a converter of its own, which cannot take a required value.
        if (type.Type.IsGenericType && type.Type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)) return;
        if (IsUnfillableStruct(type))
            throw new NotSupportedException(
                $"{type.Type.FullName} is a struct that cannot be filled: its values are set by a constructor or are " +
                "get-only or fields, which JSON does not use, so it would always be empty. Make it a class or record, " +
                "or give it settable properties.");
        var nullability = new NullabilityInfoContext();
        foreach (var property in type.Properties)
        {
            if (property.IsRequired) continue;
            property.IsRequired = property.AssociatedParameter is { } parameter
                ? !parameter.HasDefaultValue && !MayBeNull(parameter, nullability)
                : property.Set is not null && property.PropertyType.IsValueType
                    && Nullable.GetUnderlyingType(property.PropertyType) is null;
        }
    }

    // A struct whose readable values nothing can set: a constructor is not used for a struct (it has a default one),
    // so every value would silently stay 0. KeyValuePair, Point and structs with settable properties are fine.
    private static bool IsUnfillableStruct(JsonTypeInfo type) =>
        type.Type.IsValueType
        && !type.Properties.Any(p => p.Set is not null || p.AssociatedParameter is not null)
        && (type.Properties.Count > 0
            || type.Type.GetFields(BindingFlags.Instance | BindingFlags.Public).Length > 0);

    // Code without nullable annotations says nothing about it, which is taken to mean that a value is expected.
    private static bool MayBeNull(JsonParameterInfo parameter, NullabilityInfoContext nullability) =>
        parameter.ParameterType.IsValueType
            ? Nullable.GetUnderlyingType(parameter.ParameterType) is not null
            : parameter.AttributeProvider is ParameterInfo declared
                && nullability.Create(declared).WriteState == NullabilityState.Nullable;

    /// <summary>Templates without <c>@model</c> compile to <c>object</c> and get an ExpandoObject.</summary>
    public static object? FromJson(Type modelType, string json, JsonModelBinding binding = JsonModelBinding.Complete)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            if (modelType != typeof(object))
            {
                var options = binding switch
                {
                    JsonModelBinding.Lenient => SerializerOptions,
                    JsonModelBinding.Exact => ExactDataOptions,
                    _ => CompleteDataOptions,
                };
                return JsonSerializer.Deserialize(json, modelType, options);
            }

            using var document = JsonDocument.Parse(json);
            return ToDynamic(document.RootElement);
        }
        catch (JsonException ex)
        {
            // JsonException positions are zero based.
            throw new ReportModelException(ex.LineNumber is { } line
                ? $"Invalid JSON for the report model at line {line + 1}, position {ex.BytePositionInLine + 1}: {ex.Message}"
                : $"The JSON does not fit the report model: {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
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
                // Always decimal, so that 7 / 2 is 3.5 whether the JSON says 7 or 7.0, and money stays exact. A number
                // decimal cannot hold is an error: a double would print infinity or lose digits on a document.
                return element.TryGetDecimal(out var m)
                    ? m
                    : throw new ReportModelException(
                        $"The number {element.GetRawText()} in the JSON is outside what a report can print exactly (28 digits).");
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
