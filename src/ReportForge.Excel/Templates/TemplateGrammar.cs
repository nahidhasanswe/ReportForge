namespace AspNet.Core.ReportForge.Excel;

/// <summary>One piece of a cell's text: plain text, a value to fill in, or a repeating-region marker.</summary>
internal abstract record Token;

/// <summary>Text that stays as it is.</summary>
internal sealed record LiteralToken(string Text) : Token;

/// <summary>
/// A value to fill in: <c>{{Customer.Name}}</c>, <c>{{Items.Qty:#,##0}}</c> or <c>{{.}}</c> (an empty <see cref="Path"/>,
/// the current item of a repeating region).
/// </summary>
internal sealed record HoleToken(string[] Path, string? Format, string Source) : Token;

/// <summary><c>{{#Items}}</c> or <c>{{/Items}}</c>: the first or last row of a repeating region.</summary>
internal sealed record MarkerToken(bool IsStart, string[] Path, string Source) : Token;

/// <summary>
/// The syntax of placeholders in template cells. There is nothing to evaluate: a placeholder is a name, or names joined
/// by dots, to look up in the model. Hand-written scanning, with no backtracking, so cell text cannot make it slow.
/// </summary>
internal static class TemplateGrammar
{
    public const int MaxPathSegments = 8;
    public const int MaxNameLength = 64;
    public const int MaxFormatLength = 64;

    /// <summary>Splits a cell's text into tokens. Returns false, with the reason, when a placeholder is not valid.</summary>
    public static bool TryScan(string text, out List<Token> tokens, out string? error)
    {
        tokens = [];
        error = null;
        var position = 0;
        while (position < text.Length)
        {
            var open = text.IndexOf("{{", position, StringComparison.Ordinal);
            if (open < 0)
            {
                tokens.Add(new LiteralToken(text[position..]));
                break;
            }
            if (open > position) tokens.Add(new LiteralToken(text[position..open]));

            var close = text.IndexOf("}}", open + 2, StringComparison.Ordinal);
            if (close < 0)
            {
                error = "A placeholder is opened with '{{' but never closed with '}}'.";
                return false;
            }
            if (!TryParse(text[(open + 2)..close], out var token, out error)) return false;
            tokens.Add(token!);
            position = close + 2;
        }
        return true;
    }

    private static bool TryParse(string inner, out Token? token, out string? error)
    {
        token = null;
        var source = "{{" + inner + "}}";
        inner = inner.Trim();
        if (inner.Length == 0)
        {
            error = "A placeholder is empty.";
            return false;
        }

        if (inner[0] is '#' or '/')
        {
            if (!TryPath(inner[1..].Trim(), allowItem: false, out var markerPath, out error)) return false;
            token = new MarkerToken(inner[0] == '#', markerPath, source);
            return true;
        }

        // The first ':' separates the format; formats such as hh:mm:ss may contain more.
        var colon = inner.IndexOf(':');
        var pathText = colon < 0 ? inner : inner[..colon].Trim();
        string? format = null;
        if (colon >= 0)
        {
            format = inner[(colon + 1)..].Trim();
            if (format.Length == 0 || format.Length > MaxFormatLength || format.Contains('{') || format.Contains('}'))
            {
                error = $"The format in {source} is empty, too long or contains braces.";
                return false;
            }
        }

        if (!TryPath(pathText, allowItem: true, out var path, out error)) return false;
        token = new HoleToken(path, format, source);
        return true;
    }

    private static bool TryPath(string text, bool allowItem, out string[] path, out string? error)
    {
        path = [];
        error = null;
        if (text == "." && allowItem) return true;

        var names = text.Split('.');
        if (names.Length > MaxPathSegments)
        {
            error = $"'{Shorten(text)}' has more than {MaxPathSegments} parts.";
            return false;
        }
        foreach (var name in names)
        {
            if (!IsName(name))
            {
                error = $"'{Shorten(text)}' is not a valid name. Use letters, digits and '_', starting with a letter or '_', joined by '.'.";
                return false;
            }
        }
        path = names;
        return true;
    }

    private static bool IsName(string name)
    {
        if (name.Length is 0 or > MaxNameLength) return false;
        if (!(char.IsAsciiLetter(name[0]) || name[0] == '_')) return false;
        foreach (var c in name) if (!(char.IsAsciiLetterOrDigit(c) || c == '_')) return false;
        return true;
    }

    private static string Shorten(string text) => text.Length <= 40 ? text : text[..40] + "...";
}
