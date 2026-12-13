namespace AspNet.Core.ReportForge;

/// <summary>What to do with a <see cref="decimal"/> that Excel cannot hold exactly. Excel numbers are doubles, good for about 15 digits.</summary>
public enum DecimalPolicy
{
    /// <summary>
    /// A value that survives the trip through a double unchanged is written as a number. Any other value is written as
    /// text with every digit, so that money is never rounded without being noticed. The default.
    /// </summary>
    NumberOrText,

    /// <summary>A value that does not fit exactly fails the render.</summary>
    Throw,

    /// <summary>Always a number. Digits beyond about 15 are lost. Choose it only where sums in Excel matter more than the last digits.</summary>
    RoundToDouble,
}

/// <summary>How a <see cref="DateTimeOffset"/> is written, since Excel dates have no time zone.</summary>
public enum DateTimeOffsetPolicy
{
    /// <summary>The date and time as they read in the value's own offset. The offset itself is not kept. The default.</summary>
    PreserveWallClock,

    /// <summary>The same moment in UTC.</summary>
    ConvertToUtc,
}

/// <summary>What happens to text from the data that starts like a formula (<c>=</c>, <c>+</c>, <c>-</c>, <c>@</c>).</summary>
public enum FormulaInjectionPolicy
{
    /// <summary>It is written as text, with the quote prefix that keeps Excel from turning it into a formula on edit. The default.</summary>
    TreatAsText,

    /// <summary>
    /// Text from the data that starts with <c>=</c> becomes a formula. Anyone who controls the data can then make the
    /// workbook run formulas, such as ones that send cell contents to a web address, on the machine that opens it. Only for
    /// reports whose data comes from nobody but you.
    /// </summary>
    UnsafeAllowFormulas,
}
