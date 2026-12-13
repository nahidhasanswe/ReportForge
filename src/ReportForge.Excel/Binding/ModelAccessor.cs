using System.Collections;
using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>
/// Looks names up in a model: public properties of .NET objects, and keys of dictionaries. Nothing else is read, so a
/// template can only reach data the application put in the model. Accessors are built once per type and name.
/// </summary>
internal static class ModelAccessor
{
    private const int MaxCachedAccessors = 4_096;
    private static readonly ConcurrentDictionary<(Type, string), Func<object, object?>?> Accessors = new();

    /// <summary>Follows <paramref name="path"/> from <paramref name="scope"/>. A null on the way gives null: an optional part of the model that is not there.</summary>
    /// <returns>False when a name does not exist, which is a mistake in the template or the model, not an empty value.</returns>
    public static bool TryGet(object? scope, string[] path, out object? value, out string? missing)
    {
        value = scope;
        missing = null;
        foreach (var name in path)
        {
            if (value is null) return true;
            if (!TryMember(value, name, out value))
            {
                missing = name;
                return false;
            }
        }
        return true;
    }

    private static bool TryMember(object owner, string name, out object? value)
    {
        value = null;
        switch (owner)
        {
            case IReadOnlyDictionary<string, object?> readOnly:
                return Lookup(readOnly.TryGetValue(name, out value) ? (true, value) : FirstIgnoringCase(readOnly, name), out value);
            case IDictionary<string, object?> dictionary:
                return Lookup(dictionary.TryGetValue(name, out value) ? (true, value) : FirstIgnoringCase(dictionary, name), out value);
            case IDictionary other:
                // Dictionary<string, int> and the like. Only text keys are names.
                if (other.Contains(name)) { value = other[name]; return true; }
                foreach (DictionaryEntry entry in other)
                    if (entry.Key is string key && string.Equals(key, name, StringComparison.OrdinalIgnoreCase)) { value = entry.Value; return true; }
                return false;
        }

        var type = owner.GetType();
        if (IsOffLimits(type)) return false;
        var accessor = Accessors.GetOrAdd((type, name), static key => Build(key.Item1, key.Item2));
        if (Accessors.Count > MaxCachedAccessors) Accessors.Clear();   // names come from templates, so this stays small; the bound is for safety
        if (accessor is null) return false;

        value = accessor(owner);
        return value is null || !IsOffLimits(value.GetType());
    }

    private static bool Lookup((bool Found, object? Value) result, out object? value)
    {
        value = result.Value;
        return result.Found;
    }

    private static (bool, object?) FirstIgnoringCase(IEnumerable<KeyValuePair<string, object?>> pairs, string name)
    {
        foreach (var pair in pairs)
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)) return (true, pair.Value);
        return (false, null);
    }

    private static Func<object, object?>? Build(Type type, string name)
    {
        PropertyInfo? property;
        try
        {
            property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance)
                       ?? type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        }
        catch (AmbiguousMatchException)
        {
            return null;
        }
        if (property is null || property.GetIndexParameters().Length > 0 || property.GetMethod is not { IsPublic: true }) return null;
        if (IsOffLimits(property.PropertyType)) return null;

        var instance = Expression.Parameter(typeof(object));
        var read = Expression.Convert(Expression.Property(Expression.Convert(instance, type), property), typeof(object));
        return Expression.Lambda<Func<object, object?>>(read, instance).Compile();
    }

    /// <summary>Types a template must never reach: reflection, delegates, streams and processes.</summary>
    private static bool IsOffLimits(Type type) =>
        typeof(Type).IsAssignableFrom(type) || typeof(MemberInfo).IsAssignableFrom(type) || typeof(Assembly).IsAssignableFrom(type)
        || typeof(Module).IsAssignableFrom(type) || typeof(Delegate).IsAssignableFrom(type) || typeof(Stream).IsAssignableFrom(type)
        || typeof(System.Diagnostics.Process).IsAssignableFrom(type) || typeof(System.Runtime.InteropServices.SafeHandle).IsAssignableFrom(type)
        || (type.Namespace?.StartsWith("System.Reflection", StringComparison.Ordinal) ?? false);

    /// <summary>
    /// The items of a list in the model, at most <paramref name="most"/> of them: the count is checked before the
    /// list is copied, and a list that does not tell its size is read only as far as the limit.
    /// </summary>
    /// <exception cref="ReportLimitExceededException">There are more than <paramref name="most"/>.</exception>
    /// <exception cref="ReportModelException">The value is not a list.</exception>
    public static IReadOnlyList<object?> Items(object? list, int most, string description)
    {
        switch (list)
        {
            case null:
                return [];
            case string or IDictionary or IReadOnlyDictionary<string, object?> or IDictionary<string, object?>:
                throw new ReportModelException($"{description} is not a list.");
            case IReadOnlyList<object?> alreadyBoxed when alreadyBoxed.Count <= most:
                return alreadyBoxed;
            case ICollection collection:
                ExcelLimits.Enforce("MaxRows", collection.Count, most);
                return Copy(collection, collection.Count);
            case IEnumerable sequence:
                return Copy(sequence, 16, most);
            default:
                throw new ReportModelException($"{description} is not a list.");
        }
    }

    private static List<object?> Copy(IEnumerable source, int capacity, int? most = null)
    {
        var items = new List<object?>(capacity);
        foreach (var item in source)
        {
            if (most is { } cap && items.Count >= cap) throw new ReportLimitExceededException("MaxRows", (long)cap + 1, cap);
            items.Add(item);
        }
        return items;
    }
}
