using System.Globalization;
using ClosedXML.Excel;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>The rules for turning values into cells, taken from <see cref="ExcelReportOptions"/>.</summary>
/// <param name="Decimal">What to do with a decimal that Excel cannot hold exactly.</param>
/// <param name="DateTimeOffset">How a date with an offset is written.</param>
/// <param name="FormulaInjection">What to do with text that starts like a formula.</param>
/// <param name="TruncateLongText">Cut text longer than a cell can hold instead of failing. For previews only.</param>
internal sealed record CellWriteRules(
    DecimalPolicy Decimal, DateTimeOffsetPolicy DateTimeOffset, FormulaInjectionPolicy FormulaInjection, bool TruncateLongText = false)
{
    public static CellWriteRules From(ExcelReportOptions o, bool truncateLongText = false) =>
        new(o.DecimalPolicy, o.DateTimeOffsetPolicy, o.FormulaInjection, truncateLongText);
}

/// <summary>
/// The only code that puts values from a model into cells. Everything goes in as a typed value, never as something Excel
/// would read as a formula, so data such as <c>=HYPERLINK(...)</c> is shown and not run. Errors name the cell and the
/// kind of value, never the value.
/// </summary>
internal sealed class CellValueWriter(CellWriteRules rules)
{
    // Excel counts dates from 1900-01-01 but treats 1900 as a leap year: dates before March 1900 would be a day out.
    private static readonly DateTime FirstSafeDate = new(1900, 3, 1);
    // Excel keeps 15 significant digits, and the library writes 15: a whole number is exact only below 10^15.
    private const long LargestExactWholeNumber = 999_999_999_999_999;
    private const string DateFormat = "yyyy-mm-dd";
    private const string DateTimeFormat = "yyyy-mm-dd hh:mm:ss";
    private const string TimeFormat = "hh:mm:ss";

    public void Write(IXLCell cell, object? value)
    {
        switch (value)
        {
            case null:
                cell.Clear(XLClearOptions.Contents);
                break;
            case string text:
                WriteText(cell, text);
                break;
            case char c:
                WriteText(cell, c.ToString());
                break;
            case Enum e:
                WriteText(cell, e.ToString());
                break;
            case Guid g:
                WriteText(cell, g.ToString());
                break;
            case bool b:
                cell.Value = b;
                break;
            case decimal d:
                WriteDecimal(cell, d);
                break;
            case double d:
                WriteDouble(cell, d);
                break;
            case float f:
                WriteDouble(cell, double.Parse(f.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
                break;
            case sbyte or byte or short or ushort or int or uint:
                cell.Value = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                break;
            case long l:
                WriteWholeNumber(cell, l, l.ToString(CultureInfo.InvariantCulture), l is > LargestExactWholeNumber or < -LargestExactWholeNumber);
                break;
            case ulong u:
                WriteWholeNumber(cell, u, u.ToString(CultureInfo.InvariantCulture), u > LargestExactWholeNumber);
                break;
            case DateTime dt:
                WriteDate(cell, dt);
                break;
            case DateTimeOffset dto:
                WriteDate(cell, rules.DateTimeOffset == DateTimeOffsetPolicy.ConvertToUtc ? dto.UtcDateTime : dto.DateTime);
                break;
            case DateOnly date:
                WriteDate(cell, date.ToDateTime(TimeOnly.MinValue));
                break;
            case TimeOnly time:
                WriteTime(cell, time.ToTimeSpan());
                break;
            case TimeSpan span:
                WriteTime(cell, span);
                break;
            default:
                throw new ReportModelException(
                    $"The value for {Where(cell)} is of a type that cannot be written to a cell ({value.GetType().Name}).");
        }
    }

    // ---- text --------------------------------------------------------------------------------------------------------

    private void WriteText(IXLCell cell, string text)
    {
        // Line breaks are written as Excel writes them, and read back the same way: a lone '\n'.
        if (text.Contains('\r')) text = text.Replace("\r\n", "\n").Replace('\r', '\n');

        if (text.Length > ExcelLimits.MaxCellText)
        {
            if (!rules.TruncateLongText)
                throw new ReportLimitExceededException($"cell text ({Where(cell)})", text.Length, ExcelLimits.MaxCellText);
            text = text[..ExcelLimits.MaxCellText];
        }

        if (text.Length > 0 && text[0] == '=' && rules.FormulaInjection == FormulaInjectionPolicy.UnsafeAllowFormulas)
        {
            cell.FormulaA1 = text[1..];
            return;
        }

        // Always text. A value that starts like a formula also gets the quote prefix, so that editing the cell
        // in Excel keeps it as text.
        cell.Value = text;
        cell.Style.IncludeQuotePrefix = text.Length > 0 && StartsLikeFormula(text[0]);
    }

    private static bool StartsLikeFormula(char first) => first is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n';

    // ---- numbers -----------------------------------------------------------------------------------------------------

    private void WriteDecimal(IXLCell cell, decimal value)
    {
        // Excel keeps 15 significant digits. Converting to a double and back rounds to 15, so equality means nothing is lost.
        bool exact;
        try { exact = (decimal)(double)value == value; }
        catch (OverflowException) { exact = false; }       // too large to come back from a double
        if (exact || rules.Decimal == DecimalPolicy.RoundToDouble)
        {
            cell.Value = (double)value;
            return;
        }
        if (rules.Decimal == DecimalPolicy.Throw)
            throw new ReportModelException(
                $"The decimal value for {Where(cell)} has more digits than Excel can hold exactly (15). " +
                "Round it, or set DecimalPolicy to NumberOrText or RoundToDouble.");

        // NumberOrText: every digit, as text.
        cell.Value = value.ToString(CultureInfo.InvariantCulture);
        cell.Style.IncludeQuotePrefix = false;
    }

    private void WriteDouble(IXLCell cell, double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            throw new ReportModelException($"The value for {Where(cell)} is not a number Excel can hold (NaN or infinity).");
        cell.Value = value;
    }

    private void WriteWholeNumber(IXLCell cell, double asDouble, string digits, bool beyondExact)
    {
        if (!beyondExact || rules.Decimal == DecimalPolicy.RoundToDouble)
        {
            cell.Value = asDouble;
            return;
        }
        if (rules.Decimal == DecimalPolicy.Throw)
            throw new ReportModelException(
                $"The whole number for {Where(cell)} is too large for Excel to hold exactly. " +
                "Set DecimalPolicy to NumberOrText or RoundToDouble.");
        cell.Value = digits;
        cell.Style.IncludeQuotePrefix = false;
    }

    // ---- dates -------------------------------------------------------------------------------------------------------

    private void WriteDate(IXLCell cell, DateTime value)
    {
        if (value < FirstSafeDate)
        {
            // Written as it reads: a serial number would be a day out, or not exist.
            cell.Value = value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            cell.Style.IncludeQuotePrefix = false;
            return;
        }
        var format = cell.Style.NumberFormat;
        var keepsTemplateFormat = !IsGeneral(format);
        cell.Value = value;
        if (!keepsTemplateFormat) cell.Style.NumberFormat.Format = value.TimeOfDay == TimeSpan.Zero ? DateFormat : DateTimeFormat;
    }

    private static void WriteTime(IXLCell cell, TimeSpan value)
    {
        var keepsTemplateFormat = !IsGeneral(cell.Style.NumberFormat);
        cell.Value = value;
        if (!keepsTemplateFormat) cell.Style.NumberFormat.Format = value < TimeSpan.Zero || value >= TimeSpan.FromDays(1) ? "[h]:mm:ss" : TimeFormat;
    }

    private static bool IsGeneral(IXLNumberFormat format) =>
        format.NumberFormatId == 0 || string.Equals(format.Format, "General", StringComparison.OrdinalIgnoreCase) || format.Format.Length == 0;

    private static string Where(IXLCell cell) => cell.Address.ToString(XLReferenceStyle.A1, includeSheet: true);
}
