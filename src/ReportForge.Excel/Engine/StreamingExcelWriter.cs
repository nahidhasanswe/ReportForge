using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>
/// Makes a workbook from a header and a stream of rows, one row at a time. The template package is the starting point, so its
/// styles, widths and frozen panes carry over as they are; only the sheet's data is replaced, by a SAX-style writer. Strings are
/// written inline (no shared string table to grow), and styles are registered once per column, not per cell.
/// </summary>
internal static class StreamingExcelWriter
{
    private const int LimitCheckEvery = 1024;

    private sealed record Column(int Number, string Letter, string[] Path, string? Format, uint BaseStyle);

    /// <summary>Writes the workbook, made from the template, to <paramref name="output"/> and returns its row count.</summary>
    public static async Task<long> WriteAsync<TRow>(
        byte[] template, FileStream output, IAsyncEnumerable<TRow> rows, ExcelLimits limits, CellWriteRules rules, CancellationToken ct)
    {
        using var source = SpreadsheetDocument.Open(new MemoryStream(template, writable: false), false);
        var sourceBook = source.WorkbookPart ?? throw new ReportTemplateException("The template has no workbook part.");
        var sheets = sourceBook.Workbook.Sheets?.Elements<Sheet>().ToList() ?? [];
        if (sheets.Count != 1)
            throw new ReportTemplateException($"A streaming export template has exactly one sheet; this one has {sheets.Count}.");
        var sourceSheet = sheets[0];
        var worksheet = ((WorksheetPart)sourceBook.GetPartById(sourceSheet.Id!.Value!)).Worksheet;
        var data = worksheet.GetFirstChild<SheetData>() ?? throw new ReportTemplateException("The sheet has no data.");
        var strings = sourceBook.SharedStringTablePart?.SharedStringTable;

        var (header, rowTemplate) = Split(data, strings);
        var columns = Columns(rowTemplate, strings);
        if (columns.Count == 0) throw new ReportTemplateException("The row with placeholders has no placeholder in a cell.");

        // A new package, written part by part straight into the file: a zip archive in create mode compresses each entry as it is
        // written, where the package classes (or a package opened for update) keep what they write in memory until the end.
        // The template's look comes along as its styles and theme; its other parts (images, tables, charts, properties) do not.
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var styles = new Styles(sourceBook);
        var hasTheme = sourceBook.ThemePart is not null;
        WriteSmallParts(archive, sourceSheet, hasTheme);
        long written = 0;
        using (var entryStream = archive.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Fastest).Open())
        using (var sheetStream = new CountingStream(entryStream))
        using (var writer = OpenXmlWriter.Create(sheetStream))
        {
            writer.WriteStartElement(new Worksheet());
            foreach (var kind in new OpenXmlElement?[]
                     {
                         worksheet.SheetProperties, worksheet.GetFirstChild<SheetViews>(), worksheet.SheetFormatProperties, worksheet.GetFirstChild<Columns>(),
                     })
                if (kind is not null) writer.WriteElement(kind.CloneNode(true));

            writer.WriteStartElement(new SheetData());
            foreach (var row in header)
            {
                writer.WriteElement(Inline(row, strings));
                written++;
            }
            var lastHeaderRow = header.Count == 0 ? 0 : (long)(header[^1].RowIndex?.Value ?? 0);
            written = Math.Max(written, lastHeaderRow);

            // Empty rows between the header and the row of placeholders keep their place (they need no cells).
            var number = Math.Max(lastHeaderRow, (long)(rowTemplate.RowIndex?.Value ?? 0) - 1);
            var encoder = new Encoder(rules, styles);
            await foreach (var item in rows.WithCancellation(ct))
            {
                ct.ThrowIfCancellationRequested();
                number++;
                if (number > limits.MaxStreamingRows) throw new ReportLimitExceededException("MaxStreamingRows", number, limits.MaxStreamingRows);
                if (item is null) throw new ReportModelException($"Row {number} is null.");

                writer.WriteStartElement(new Row { RowIndex = (uint)number });
                foreach (var column in columns)
                {
                    if (!ModelAccessor.TryGet(item, column.Path, out var value, out var missing))
                        throw new ReportModelException($"Row {number} has no value named '{missing}', which column {column.Letter} reads.");
                    writer.WriteElement(encoder.Encode(column, number, value));
                }
                writer.WriteEndElement();

                if (number % LimitCheckEvery == 0)
                {
                    // What is written so far is compressed in the file and as the sheet's XML before compression: either can run away.
                    if (sheetStream.Count > limits.MaxStreamingUncompressedBytes)
                        throw new ReportLimitExceededException("MaxStreamingUncompressedBytes", sheetStream.Count, limits.MaxStreamingUncompressedBytes);
                    if (output.Length > limits.MaxOutputBytes)
                        throw new ReportLimitExceededException("MaxOutputBytes", output.Length, limits.MaxOutputBytes);
                }
            }
            writer.WriteEndElement();           // sheetData

            var lastRow = number;
            // The filter on the header, widened to the last row.
            if (worksheet.GetFirstChild<AutoFilter>() is { } filter && FilterRange(filter.Reference?.Value, lastRow) is { } range)
            {
                var copy = (AutoFilter)filter.CloneNode(true);
                copy.Reference = range;
                writer.WriteElement(copy);
            }
            var merges = worksheet.GetFirstChild<MergeCells>();
            if (merges is not null)
            {
                var kept = merges.Elements<MergeCell>().Where(m => RowOf(m.Reference?.Value) is { } r && r <= lastHeaderRow).Select(m => (MergeCell)m.CloneNode(true)).ToList();
                if (kept.Count > 0)
                {
                    writer.WriteStartElement(new MergeCells { Count = (uint)kept.Count });
                    foreach (var merge in kept) writer.WriteElement(merge);
                    writer.WriteEndElement();
                }
            }
            foreach (OpenXmlElement? tail in new OpenXmlElement?[]
                     {
                         worksheet.GetFirstChild<PrintOptions>(), worksheet.GetFirstChild<PageMargins>(), worksheet.GetFirstChild<PageSetup>(), worksheet.GetFirstChild<HeaderFooter>(),
                     })
                if (tail is not null) writer.WriteElement(tail.CloneNode(true));
            writer.WriteEndElement();           // worksheet
            written = lastRow;
        }

        using (var stylesStream = archive.CreateEntry("xl/styles.xml", CompressionLevel.Fastest).Open())
            styles.WriteTo(stylesStream);
        if (sourceBook.ThemePart is { } theme)
        {
            using var themeStream = archive.CreateEntry("xl/theme/theme1.xml", CompressionLevel.Fastest).Open();
            using var themeData = theme.GetStream();
            themeData.CopyTo(themeStream);
        }
        return written;
    }

    private const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    private static void WriteSmallParts(ZipArchive archive, Sheet sheet, bool hasTheme)
    {
        void Part(string name, Action<XmlWriter> write)
        {
            using var entry = archive.CreateEntry(name, CompressionLevel.Fastest).Open();
            using var xml = XmlWriter.Create(entry, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = false, NewLineHandling = NewLineHandling.Entitize });
            xml.WriteStartDocument(true);
            write(xml);
        }

        Part("[Content_Types].xml", xml =>
        {
            xml.WriteStartElement("Types", "http://schemas.openxmlformats.org/package/2006/content-types");
            xml.WriteStartElement("Default"); xml.WriteAttributeString("Extension", "rels"); xml.WriteAttributeString("ContentType", "application/vnd.openxmlformats-package.relationships+xml"); xml.WriteEndElement();
            xml.WriteStartElement("Default"); xml.WriteAttributeString("Extension", "xml"); xml.WriteAttributeString("ContentType", "application/xml"); xml.WriteEndElement();
            void Override(string part, string type) { xml.WriteStartElement("Override"); xml.WriteAttributeString("PartName", part); xml.WriteAttributeString("ContentType", type); xml.WriteEndElement(); }
            Override("/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml");
            Override("/xl/worksheets/sheet1.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml");
            Override("/xl/styles.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml");
            if (hasTheme) Override("/xl/theme/theme1.xml", "application/vnd.openxmlformats-officedocument.theme+xml");
            xml.WriteEndElement();
        });
        Part("_rels/.rels", xml =>
        {
            xml.WriteStartElement("Relationships", PackageRelNs);
            xml.WriteStartElement("Relationship"); xml.WriteAttributeString("Id", "rId1");
            xml.WriteAttributeString("Type", RelNs + "/officeDocument"); xml.WriteAttributeString("Target", "xl/workbook.xml"); xml.WriteEndElement();
            xml.WriteEndElement();
        });
        Part("xl/workbook.xml", xml =>
        {
            xml.WriteStartElement("workbook", MainNs);
            xml.WriteStartElement("sheets");
            xml.WriteStartElement("sheet");
            xml.WriteAttributeString("name", sheet.Name?.Value ?? "Sheet1");
            xml.WriteAttributeString("sheetId", "1");
            if (sheet.State?.Value is { } state && state != SheetStateValues.Visible) xml.WriteAttributeString("state", state == SheetStateValues.Hidden ? "hidden" : "veryHidden");
            xml.WriteAttributeString("r", "id", RelNs, "rId1");
            xml.WriteEndElement(); xml.WriteEndElement(); xml.WriteEndElement();
        });
        Part("xl/_rels/workbook.xml.rels", xml =>
        {
            xml.WriteStartElement("Relationships", PackageRelNs);
            void Link(string id, string type, string target) { xml.WriteStartElement("Relationship"); xml.WriteAttributeString("Id", id); xml.WriteAttributeString("Type", RelNs + "/" + type); xml.WriteAttributeString("Target", target); xml.WriteEndElement(); }
            Link("rId1", "worksheet", "worksheets/sheet1.xml");
            Link("rId2", "styles", "styles.xml");
            if (hasTheme) Link("rId3", "theme", "theme/theme1.xml");
            xml.WriteEndElement();
        });
    }

    // ---- the template ------------------------------------------------------------------------------------------------

    private static (List<Row> Header, Row RowTemplate) Split(SheetData data, SharedStringTable? strings)
    {
        var header = new List<Row>();
        Row? template = null;
        foreach (var row in data.Elements<Row>())
        {
            if (template is not null)
            {
                if (row.Elements<Cell>().Any(c => TextOf(c, strings).Length > 0))
                    throw new ReportTemplateException("A streaming export template has nothing below its row of placeholders: totals and notes are not supported.");
                continue;
            }
            if (row.Elements<Cell>().Any(c => TextOf(c, strings).Contains("{{", StringComparison.Ordinal))) template = row;
            else header.Add(row);
        }
        return (header, template ?? throw new ReportTemplateException(
            "A streaming export template needs a row of placeholders ({{Name}} in each cell) below its header."));
    }

    private static List<Column> Columns(Row rowTemplate, SharedStringTable? strings)
    {
        var columns = new List<Column>();
        foreach (var cell in rowTemplate.Elements<Cell>())
        {
            var text = TextOf(cell, strings);
            var reference = cell.CellReference?.Value ?? "";
            var number = ColumnNumber(reference);
            var style = cell.StyleIndex?.Value ?? 0;
            if (text.Length == 0) continue;           // an empty styled cell: nothing to fill
            if (!TemplateGrammar.TryScan(text, out var tokens, out var error))
                throw new ReportTemplateException([new ReportTemplateProblem(reference, error ?? "Not a valid placeholder.")]);
            if (tokens is not [HoleToken { Path.Length: > 0 } hole])
                throw new ReportTemplateException([new ReportTemplateProblem(reference,
                    "In a streaming export each cell of the placeholder row is exactly one placeholder, such as {{Name}} or {{Price:#,##0.00}}.")]);
            columns.Add(new Column(number, ColumnLetters(number), hole.Path, hole.Format, style));
        }
        return columns;
    }

    private static string TextOf(Cell cell, SharedStringTable? strings)
    {
        if (cell.DataType?.Value == CellValues.SharedString && int.TryParse(cell.CellValue?.Text, out var index) && strings is not null)
            return strings.Elements<SharedStringItem>().ElementAtOrDefault(index)?.InnerText ?? "";
        if (cell.DataType?.Value == CellValues.InlineString) return cell.InlineString?.InnerText ?? "";
        return cell.DataType?.Value == CellValues.String ? cell.CellValue?.Text ?? "" : "";
    }

    // Header text written inline, so that the new sheet needs no shared strings of its own.
    private static Row Inline(Row row, SharedStringTable? strings)
    {
        var copy = (Row)row.CloneNode(true);
        copy.Spans = null;
        foreach (var cell in copy.Elements<Cell>().ToList())
        {
            if (cell.DataType?.Value != CellValues.SharedString) continue;
            var text = TextOf(cell, strings);
            cell.DataType = CellValues.InlineString;
            cell.CellValue = null;
            cell.InlineString = new InlineString(new Text(text) { Space = SpaceProcessingModeValues.Preserve });
        }
        return copy;
    }

    // "A1:C1" with the last row 500 is "A1:C500"; null when the range cannot be read.
    private static string? FilterRange(string? reference, long lastRow)
    {
        var parts = reference?.Split(':');
        if (parts is not { Length: 2 }) return null;
        var first = RowOf(parts[0]);
        if (first is null) return null;
        var end = parts[1].TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        return end.Length == 0 ? null : $"{parts[0]}:{end}{Math.Max(lastRow, first.Value)}";
    }

    private sealed class CountingStream(Stream inner) : Stream
    {
        public long Count { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { Count += count; inner.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { Count += buffer.Length; inner.Write(buffer); }
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }

    private static int? RowOf(string? reference)
    {
        if (reference is null) return null;
        var last = reference.Split(':')[^1];
        var digits = new string(last.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var row) ? row : null;
    }

    private static int ColumnNumber(string reference)
    {
        var number = 0;
        foreach (var c in reference)
        {
            if (!char.IsAsciiLetter(c)) break;
            number = number * 26 + (char.ToUpperInvariant(c) - 'A' + 1);
        }
        return number;
    }

    internal static string ColumnLetters(int number)
    {
        var letters = new StringBuilder();
        for (; number > 0; number = (number - 1) / 26) letters.Insert(0, (char)('A' + (number - 1) % 26));
        return letters.ToString();
    }

    // ---- styles ------------------------------------------------------------------------------------------------------

    /// <summary>The workbook's cell formats. A variant of a column's style (with a date format, say) is added once and reused.</summary>
    private sealed class Styles
    {
        private readonly Stylesheet _sheet;
        private readonly Dictionary<(uint, string), uint> _variants = [];
        private uint _nextFormatId;

        public Styles(WorkbookPart template)
        {
            // The template's own styles, so that every style index in its cells means the same here.
            _sheet = template.WorkbookStylesPart?.Stylesheet is { } own
                ? (Stylesheet)own.CloneNode(true)
                : new Stylesheet(
                    new Fonts(new Font()) { Count = 1 }, new Fills(new Fill(new PatternFill { PatternType = PatternValues.None })) { Count = 1 },
                    new Borders(new Border()) { Count = 1 }, new CellFormats(new CellFormat()) { Count = 1 });
            _sheet.CellFormats ??= new CellFormats(new CellFormat()) { Count = 1 };
            _nextFormatId = Math.Max(164, (_sheet.NumberingFormats?.Elements<NumberingFormat>().Select(n => n.NumberFormatId?.Value ?? 0).DefaultIfEmpty(0u).Max() ?? 0) + 1);
        }

        public bool IsGeneral(uint style)
        {
            var format = Format(style);
            var id = format.NumberFormatId?.Value ?? 0;
            if (id == 0) return true;
            var custom = _sheet.NumberingFormats?.Elements<NumberingFormat>().FirstOrDefault(n => n.NumberFormatId?.Value == id)?.FormatCode?.Value;
            return custom is not null && custom.Equals("General", StringComparison.OrdinalIgnoreCase);
        }

        private CellFormat Format(uint style) => _sheet.CellFormats!.Elements<CellFormat>().ElementAtOrDefault((int)style) ?? new CellFormat();

        public uint WithNumberFormat(uint style, string code) => Variant(style, "n:" + code, format =>
        {
            format.NumberFormatId = NumberFormatId(code);
            format.ApplyNumberFormat = true;
        });

        public uint WithQuotePrefix(uint style) => Variant(style, "q", format => format.QuotePrefix = true);

        public uint WithoutQuotePrefix(uint style) => Variant(style, "-q", format => format.QuotePrefix = null);

        private uint Variant(uint style, string key, Action<CellFormat> change)
        {
            if (_variants.TryGetValue((style, key), out var found)) return found;
            var format = (CellFormat)Format(style).CloneNode(true);
            change(format);
            var formats = _sheet.CellFormats!;
            formats.Append(format);
            formats.Count = (uint)formats.Elements<CellFormat>().Count();
            return _variants[(style, key)] = formats.Count.Value - 1;
        }

        private uint NumberFormatId(string code)
        {
            _sheet.NumberingFormats ??= new NumberingFormats { Count = 0 };
            var existing = _sheet.NumberingFormats.Elements<NumberingFormat>().FirstOrDefault(n => n.FormatCode?.Value == code);
            if (existing is not null) return existing.NumberFormatId!.Value;
            var created = new NumberingFormat { NumberFormatId = _nextFormatId++, FormatCode = code };
            _sheet.NumberingFormats.Append(created);
            _sheet.NumberingFormats.Count = (uint)_sheet.NumberingFormats.Elements<NumberingFormat>().Count();
            // The numbering formats come first in a stylesheet.
            if (_sheet.NumberingFormats.Parent is null) _sheet.InsertAt(_sheet.NumberingFormats, 0);
            return created.NumberFormatId!.Value;
        }

        public void WriteTo(Stream stream)
        {
            using var xml = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = false, NewLineHandling = NewLineHandling.Entitize });
            xml.WriteStartDocument(true);
            _sheet.WriteTo(xml);
        }
    }

    // ---- values ------------------------------------------------------------------------------------------------------

    /// <summary>Writes values by the rules <see cref="CellValueWriter"/> follows for the document engine, as raw cells.</summary>
    private sealed class Encoder(CellWriteRules rules, Styles styles)
    {
        private const double LargestExactWholeNumber = 999_999_999_999_999;
        private static readonly DateTime FirstSafeDate = new(1900, 3, 1);
        private readonly Dictionary<Column, uint> _columnStyles = [];

        private uint StyleOf(Column column)
        {
            if (_columnStyles.TryGetValue(column, out var style)) return style;
            style = column.Format is { } code && !code.Equals("General", StringComparison.OrdinalIgnoreCase)
                ? styles.WithNumberFormat(column.BaseStyle, code)
                : column.BaseStyle;
            return _columnStyles[column] = style;
        }

        public Cell Encode(Column column, long row, object? value)
        {
            var reference = column.Letter + row.ToString(CultureInfo.InvariantCulture);
            var style = StyleOf(column);
            switch (value)
            {
                case null:
                    return Blank(reference, style);
                case string text:
                    return Text(reference, style, text, column, row);
                case char c:
                    return Text(reference, style, c.ToString(), column, row);
                case Enum e:
                    return Text(reference, style, e.ToString(), column, row);
                case Guid g:
                    return Text(reference, style, g.ToString(), column, row);
                case bool b:
                    return new Cell { CellReference = reference, StyleIndex = style, DataType = CellValues.Boolean, CellValue = new CellValue(b ? "1" : "0") };
                case decimal d:
                    return Decimal(reference, style, d, column, row);
                case double d:
                    return Number(reference, style, Finite(d, column, row));
                case float f:
                    return Number(reference, style, Finite(double.Parse(f.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), column, row));
                case sbyte or byte or short or ushort or int or uint:
                    return Number(reference, style, Convert.ToDouble(value, CultureInfo.InvariantCulture));
                case long l:
                    return Whole(reference, style, l, l.ToString(CultureInfo.InvariantCulture), l is > (long)LargestExactWholeNumber or < -(long)LargestExactWholeNumber, column, row);
                case ulong u:
                    return Whole(reference, style, u, u.ToString(CultureInfo.InvariantCulture), u > (ulong)LargestExactWholeNumber, column, row);
                case DateTime dt:
                    return Date(reference, style, dt);
                case DateTimeOffset dto:
                    return Date(reference, style, rules.DateTimeOffset == DateTimeOffsetPolicy.ConvertToUtc ? dto.UtcDateTime : dto.DateTime);
                case DateOnly date:
                    return Date(reference, style, date.ToDateTime(TimeOnly.MinValue));
                case TimeOnly time:
                    return Time(reference, style, time.ToTimeSpan());
                case TimeSpan span:
                    return Time(reference, style, span);
                default:
                    throw new ReportModelException(
                        $"The value in row {row}, column {column.Letter} is of a type that cannot be written to a cell ({value.GetType().Name}).");
            }
        }

        private static Cell Blank(string reference, uint style) => new() { CellReference = reference, StyleIndex = style };

        private static Cell Number(string reference, uint style, double value) =>
            new() { CellReference = reference, StyleIndex = style, CellValue = new CellValue(value.ToString("R", CultureInfo.InvariantCulture)) };

        private static double Finite(double value, Column column, long row) =>
            double.IsNaN(value) || double.IsInfinity(value)
                ? throw new ReportModelException($"The value in row {row}, column {column.Letter} is not a number Excel can hold (NaN or infinity).")
                : value;

        private Cell Text(string reference, uint style, string text, Column column, long row)
        {
            if (text.Contains('\r')) text = text.Replace("\r\n", "\n").Replace('\r', '\n');
            if (text.Length > ExcelLimits.MaxCellText)
            {
                if (!rules.TruncateLongText)
                    throw new ReportLimitExceededException($"cell text (row {row}, column {column.Letter})", text.Length, ExcelLimits.MaxCellText);
                var keep = char.IsHighSurrogate(text[ExcelLimits.MaxCellText - 1]) ? ExcelLimits.MaxCellText - 1 : ExcelLimits.MaxCellText;   // not in the middle of a pair
                text = text[..keep];
            }
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) i++;
                else if (char.IsSurrogate(text[i]))
                    throw new ReportModelException($"The text in row {row}, column {column.Letter} has a lone surrogate (an invalid UTF-16 character) at position {i}; it cannot be written to a cell. Fix the data at its source.");
            }
            if (text.Length > 0 && text[0] == '=' && rules.FormulaInjection == FormulaInjectionPolicy.UnsafeAllowFormulas)
                return new Cell { CellReference = reference, StyleIndex = style, CellFormula = new CellFormula(Escape(text[1..])) };

            // Always text; and one that starts like a formula keeps a quote prefix, so that editing the cell in Excel keeps it text.
            if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\n') style = styles.WithQuotePrefix(style);
            return new Cell
            {
                CellReference = reference, StyleIndex = style, DataType = CellValues.InlineString,
                InlineString = new InlineString(new Text(Escape(text)) { Space = SpaceProcessingModeValues.Preserve }),
            };
        }

        // Characters XML cannot hold are written as Excel writes them (_x0001_), and text that looks like such an escape is protected
        // from being read as one.
        private static string Escape(string text)
        {
            var needs = false;
            foreach (var c in text)
                if ((c < 0x20 && c is not ('\t' or '\n' or '\r')) || c is '\uFFFE' or '\uFFFF' || char.IsSurrogate(c) || c == '_') { needs = true; break; }
            if (!needs) return text;

            var result = new StringBuilder(text.Length + 8);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '_' && LooksLikeEscape(text, i)) result.Append("_x005F_");
                else if ((c < 0x20 && c is not ('\t' or '\n' or '\r')) || c is '\uFFFE' or '\uFFFF') result.Append($"_x{(int)c:X4}_");
                else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { result.Append(c).Append(text[++i]); }
                else if (char.IsSurrogate(c)) result.Append('\uFFFD');
                else result.Append(c);
            }
            return result.ToString();
        }

        // "_x" and four hexadecimal digits and "_", as in _x0041_.
        private static bool LooksLikeEscape(string text, int at) =>
            at + 7 <= text.Length && text[at + 1] is 'x' or 'X' && text[at + 6] == '_' && text.AsSpan(at + 2, 4).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

        private Cell Decimal(string reference, uint style, decimal value, Column column, long row)
        {
            bool exact;
            try { exact = (decimal)(double)value == value; }
            catch (OverflowException) { exact = false; }
            if (exact || rules.Decimal == DecimalPolicy.RoundToDouble) return Number(reference, style, (double)value);
            if (rules.Decimal == DecimalPolicy.Throw)
                throw new ReportModelException($"The decimal value in row {row}, column {column.Letter} has more digits than Excel can hold exactly (15). " +
                                               "Round it, or set DecimalPolicy to NumberOrText or RoundToDouble.");
            return PlainText(reference, style, value.ToString(CultureInfo.InvariantCulture));
        }

        private Cell Whole(string reference, uint style, double asDouble, string digits, bool beyondExact, Column column, long row)
        {
            if (!beyondExact || rules.Decimal == DecimalPolicy.RoundToDouble) return Number(reference, style, asDouble);
            if (rules.Decimal == DecimalPolicy.Throw)
                throw new ReportModelException($"The whole number in row {row}, column {column.Letter} is too large for Excel to hold exactly. " +
                                               "Set DecimalPolicy to NumberOrText or RoundToDouble.");
            return PlainText(reference, style, digits);
        }

        // Digits kept as text: no quote prefix, whatever the column's own style says.
        private Cell PlainText(string reference, uint style, string text) => new()
        {
            CellReference = reference, StyleIndex = styles.WithoutQuotePrefix(style), DataType = CellValues.InlineString,
            InlineString = new InlineString(new Text(text)),
        };

        private Cell Date(string reference, uint style, DateTime value)
        {
            if (value < FirstSafeDate) return PlainText(reference, style, value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            if (styles.IsGeneral(style)) style = styles.WithNumberFormat(style, value.TimeOfDay == TimeSpan.Zero ? "yyyy-mm-dd" : "yyyy-mm-dd hh:mm:ss");
            return Number(reference, style, value.ToOADate());
        }

        private Cell Time(string reference, uint style, TimeSpan value)
        {
            if (styles.IsGeneral(style)) style = styles.WithNumberFormat(style, value < TimeSpan.Zero || value >= TimeSpan.FromDays(1) ? "[h]:mm:ss" : "hh:mm:ss");
            return Number(reference, style, value.TotalDays);
        }
    }
}
