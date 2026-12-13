using System.Buffers;
using System.IO.Compression;
using System.Xml;

namespace AspNet.Core.ReportForge.Excel;

/// <summary>What an accepted template contains that its author may want to know.</summary>
/// <param name="SheetNames">Every sheet, in order.</param>
/// <param name="HiddenSheets">Sheets that are hidden or very hidden. They are part of the file that is sent out.</param>
/// <param name="UncompressedBytes">The size of everything in the template once unpacked.</param>
internal sealed record TemplateInspection(
    IReadOnlyList<string> SheetNames, IReadOnlyList<string> HiddenSheets, long UncompressedBytes);

/// <summary>
/// Checks an <c>.xlsx</c> file before anything opens it. A template is a zip file of XML parts, so it is checked for
/// what a zip can do (expand without limit, name files outside itself) and for what a workbook can carry (macros, links to
/// other files, embedded objects, data connections). Only parts that are known to be harmless are allowed through; the
/// rest are named in the error. Nothing is written to disk.
/// </summary>
internal sealed class TemplatePackageInspector(ExcelLimits limits)
{
    private const string ContentTypesPart = "[Content_Types].xml";
    private const string WorkbookMainType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
    private const string OfficeDocumentRelationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";
    private const int RatioCheckFromBytes = 64 * 1024;   // small parts can compress very well without being a threat
    private const int MaxEntryNameLength = 512;

    // Content types of parts a report template may contain. Anything else is refused.
    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        WorkbookMainType,
        "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.calcChain+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.table+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.comments+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheetMetadata+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.printerSettings",
        "application/vnd.openxmlformats-officedocument.theme+xml",
        "application/vnd.openxmlformats-officedocument.drawing+xml",
        "application/vnd.openxmlformats-officedocument.drawingml.chart+xml",
        "application/vnd.openxmlformats-officedocument.vmlDrawing",
        "application/vnd.ms-office.chartstyle+xml",
        "application/vnd.ms-office.chartcolorstyle+xml",
        "application/vnd.openxmlformats-package.core-properties+xml",
        "application/vnd.openxmlformats-package.relationships+xml",
        "application/vnd.openxmlformats-officedocument.extended-properties+xml",
        "application/vnd.openxmlformats-officedocument.custom-properties+xml",
        "application/xml",
        "image/png", "image/jpeg", "image/gif", "image/bmp", "image/tiff",
    };

    // Part types that get their own explanation. Matched against the content type, ignoring case.
    private static readonly (string Contains, string Reason)[] Refused =
    [
        ("macroEnabled", "Macros are not allowed. Save the template as .xlsx, not .xlsm."),
        ("vbaProject", "Macros are not allowed."),
        ("externalLink", "Links to other workbooks are not allowed."),
        ("oleObject", "Embedded objects are not allowed."),
        ("activeX", "ActiveX controls are not allowed."),
        ("controlproperties", "Form controls are not allowed."),
        ("connections", "Data connections are not allowed."),
        ("queryTable", "Data connections are not allowed."),
        ("pivot", "Pivot tables are not supported."),
        ("slicer", "Slicers are not supported."),
        ("svg", "SVG images are not allowed. Use PNG or JPEG."),
        ("emf", "EMF images are not allowed. Use PNG or JPEG."),
        ("wmf", "WMF images are not allowed. Use PNG or JPEG."),
    ];

    // Relationship types that reach outside the template, or hold code or other files. Matched on the end of the type
    // address, so that '.../package/2006/relationships/metadata/core-properties' is not mistaken for '.../relationships/package'.
    private static readonly string[] RefusedRelationships =
    [
        "/oleObject", "/package", "/externalLink", "/vbaProject", "/connections", "/queryTable", "/control",
        "/activeXControl", "/activeXControlBinary", "/ctrlProp", "/attachedTemplate", "/frame", "/subDocument",
        "/externalLinkPath", "/webSettings",
    ];

    private static readonly string[] SafeLinkSchemes = [Uri.UriSchemeHttp, Uri.UriSchemeHttps, Uri.UriSchemeMailto];

    public TemplateInspection Inspect(byte[] template)
    {
        ArgumentNullException.ThrowIfNull(template);
        ExcelLimits.Enforce("MaxTemplateBytes", template.Length, limits.MaxTemplateBytes);

        ZipArchive archive;
        try
        {
            archive = new ZipArchive(new MemoryStream(template, writable: false), ZipArchiveMode.Read, leaveOpen: false);
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or IOException)
        {
            throw new ReportTemplateException(NotAZipReason(template));
        }

        using (archive)
        {
            ExcelLimits.Enforce("MaxTemplateEntries", archive.Entries.Count, limits.MaxTemplateEntries);

            var problems = new List<ReportTemplateProblem>();
            var parts = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName.EndsWith('/')) continue;                    // a folder entry holds nothing
                if (NameProblem(entry.FullName) is { } bad) { problems.Add(new(null, bad)); continue; }
                if (!parts.TryAdd(entry.FullName, entry))
                    problems.Add(new(null, $"The file '{entry.FullName}' appears twice in the template."));
            }

            // Everything is read once, with the real size counted as it is unpacked: the sizes the zip file claims are not trusted.
            var budget = new Budget(limits.MaxTemplateUncompressedBytes);
            var relationships = new List<(string Part, Relationship Item)>();
            string? mainWorkbook = null;
            Workbook? workbook = null;
            ContentTypes? types = null;

            if (!parts.TryGetValue(ContentTypesPart, out var typesEntry))
            {
                problems.Add(new(null, WrongFormatReason(parts.Keys) ?? $"The file has no {ContentTypesPart}, so it is not an .xlsx workbook."));
            }
            else
            {
                types = ReadContentTypes(typesEntry, budget, problems);
            }

            foreach (var (name, entry) in parts)
            {
                if (name.Equals(ContentTypesPart, StringComparison.OrdinalIgnoreCase)) continue;
                var isRels = name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase);
                var isXml = isRels || name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".vml", StringComparison.OrdinalIgnoreCase);
                try
                {
                    using var stream = new CountingStream(entry.Open(), budget, entry.CompressedLength, limits.MaxTemplateCompressionRatio, name);
                    if (isRels) ReadRelationships(name, stream, relationships, problems);
                    else if (name.Equals("xl/workbook.xml", StringComparison.OrdinalIgnoreCase)) workbook = ReadWorkbook(name, stream, problems);
                    else if (isXml) CheckXml(name, stream, problems);
                    else Drain(stream);
                }
                catch (Exception e) when (e is InvalidDataException or NotSupportedException or IOException)
                {
                    problems.Add(new(null, $"The file '{name}' cannot be read from the template ({e.GetType().Name})."));
                }
            }

            foreach (var (part, item) in relationships) CheckRelationship(part, item, problems);
            if (types is not null) CheckParts(parts.Keys, types, problems);

            mainWorkbook = relationships.FirstOrDefault(r => r.Part == "_rels/.rels" && r.Item.Type == OfficeDocumentRelationship).Item?.Target;
            if (types is not null)
            {
                if (mainWorkbook is null) problems.Add(new(null, "The file is not an Excel workbook (it has no workbook part)."));
                else if (types.Of(Normalise(mainWorkbook)) is { } mainType && !mainType.Equals(WorkbookMainType, StringComparison.OrdinalIgnoreCase)
                         && !Refused.Any(r => mainType.Contains(r.Contains, StringComparison.OrdinalIgnoreCase)))
                    problems.Add(new(null, $"The workbook part has the type '{mainType}', which is not an .xlsx workbook."));
            }

            if (problems.Count > 0) throw new ReportTemplateException(problems.Distinct().ToList());

            var sheets = workbook?.Sheets ?? [];
            ExcelLimits.Enforce("MaxSheets", sheets.Count, limits.MaxSheets);
            return new TemplateInspection(
                sheets.Select(s => s.Name).ToList(),
                sheets.Where(s => s.State is "hidden" or "veryHidden").Select(s => s.Name).ToList(),
                budget.Used);
        }
    }

    // A file that is some other spreadsheet format under an .xlsx name: say what it is and how to get a real workbook.
    private static string? WrongFormatReason(IEnumerable<string> names)
    {
        var entries = names.ToList();
        if (entries.Any(n => n.EndsWith(".iwa", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Index/", StringComparison.OrdinalIgnoreCase)))
            return "This is an Apple Numbers file, not an Excel workbook. In Numbers use File > Export To > Excel, and upload the exported .xlsx.";
        if (entries.Any(n => n.Equals("content.xml", StringComparison.OrdinalIgnoreCase)) && entries.Any(n => n.Equals("mimetype", StringComparison.OrdinalIgnoreCase)))
            return "This is an OpenDocument spreadsheet (.ods), not an Excel workbook. Save it as .xlsx (Excel Workbook) and upload that.";
        return null;
    }

    internal static string NotAZipReason(byte[] template) =>
        template.AsSpan().StartsWith(new byte[] { 0xD0, 0xCF, 0x11, 0xE0 })
            ? "This is an old Excel file (.xls), not an .xlsx workbook. Open it in Excel and save it as .xlsx."
            : "The file is not a valid .xlsx workbook (it is not a readable zip file).";

    // ---- names -------------------------------------------------------------------------------------------------------

    private static string? NameProblem(string name)
    {
        if (name.Length == 0 || name.Length > MaxEntryNameLength) return "The template holds a file with an unusable name.";
        if (name.Contains('\\') || name.Contains('\0') || name.StartsWith('/') || name.Contains(':') || name.Any(char.IsControl))
            return $"The template holds a file with a name that is not allowed ('{Printable(name)}').";
        if (name.Split('/').Any(segment => segment is ".." or "."))
            return $"The template holds a file that points outside itself ('{Printable(name)}').";
        return null;
    }

    private static string Printable(string name) =>
        new string(name.Take(80).Select(c => char.IsControl(c) ? '?' : c).ToArray());

    private static string Normalise(string target) => target.TrimStart('/');

    // ---- content types -----------------------------------------------------------------------------------------------

    private sealed class ContentTypes
    {
        public Dictionary<string, string> Overrides { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Defaults { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? Of(string part)
        {
            if (Overrides.TryGetValue(part, out var type)) return type;
            var dot = part.LastIndexOf('.');
            return dot >= 0 && Defaults.TryGetValue(part[(dot + 1)..], out type) ? type : null;
        }
    }

    private ContentTypes ReadContentTypes(ZipArchiveEntry entry, Budget budget, List<ReportTemplateProblem> problems)
    {
        var types = new ContentTypes();
        try
        {
            using var stream = new CountingStream(entry.Open(), budget, entry.CompressedLength, limits.MaxTemplateCompressionRatio, ContentTypesPart);
            using var reader = SafeReader(stream);
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element) continue;
                if (reader.LocalName == "Override" && reader.GetAttribute("PartName") is { } part && reader.GetAttribute("ContentType") is { } t1)
                    types.Overrides[Normalise(part)] = t1;
                else if (reader.LocalName == "Default" && reader.GetAttribute("Extension") is { } ext && reader.GetAttribute("ContentType") is { } t2)
                    types.Defaults[ext] = t2;
            }
        }
        catch (XmlException e)
        {
            problems.Add(new(null, XmlProblem(ContentTypesPart, e)));
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or IOException)
        {
            problems.Add(new(null, $"The file '{ContentTypesPart}' cannot be read from the template."));
        }
        return types;
    }

    private static void CheckParts(IEnumerable<string> parts, ContentTypes types, List<ReportTemplateProblem> problems)
    {
        foreach (var part in parts)
        {
            if (part.Equals(ContentTypesPart, StringComparison.OrdinalIgnoreCase)) continue;
            var type = types.Of(part);
            if (type is null)
            {
                problems.Add(new(null, $"The file '{part}' has no content type, which is not allowed."));
                continue;
            }
            if (Allowed.Contains(type)) continue;

            var reason = Refused.FirstOrDefault(r => type.Contains(r.Contains, StringComparison.OrdinalIgnoreCase)).Reason
                         ?? $"This kind of content is not supported ({type}).";
            problems.Add(new(null, $"'{part}': {reason}"));
        }

        // A type that is refused even when no part uses it (for example macros declared for the workbook itself).
        foreach (var type in types.Overrides.Values.Concat(types.Defaults.Values))
            if (!Allowed.Contains(type) && Refused.FirstOrDefault(r => type.Contains(r.Contains, StringComparison.OrdinalIgnoreCase)) is { Reason: not null } refused
                && !problems.Any(p => p.Message.EndsWith(refused.Reason)))
                problems.Add(new(null, refused.Reason));
    }

    // ---- xml ---------------------------------------------------------------------------------------------------------

    // No DTDs and no outside resolution: the defence against entity expansion and file or network reads through XML.
    private XmlReader SafeReader(Stream stream) => XmlReader.Create(stream, new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersFromEntities = 0,
        MaxCharactersInDocument = limits.MaxTemplateUncompressedBytes,
        IgnoreWhitespace = true,
        IgnoreComments = true,
        CloseInput = false,
    });

    private static string XmlProblem(string part, XmlException e) =>
        e.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("DOCTYPE", StringComparison.OrdinalIgnoreCase)
            ? $"'{part}' contains a DOCTYPE declaration, which is not allowed."
            : $"'{part}' is not well-formed XML.";

    private void CheckXml(string part, Stream stream, List<ReportTemplateProblem> problems)
    {
        try
        {
            using var reader = SafeReader(stream);
            while (reader.Read()) { }
        }
        catch (XmlException e)
        {
            problems.Add(new(null, XmlProblem(part, e)));
        }
    }

    private static void Drain(Stream stream)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(81_920);
        try { while (stream.Read(buffer, 0, buffer.Length) > 0) { } }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    // ---- workbook ----------------------------------------------------------------------------------------------------

    private sealed record Sheet(string Name, string State);
    private sealed record Workbook(List<Sheet> Sheets);

    private Workbook ReadWorkbook(string part, Stream stream, List<ReportTemplateProblem> problems)
    {
        var sheets = new List<Sheet>();
        try
        {
            using var reader = SafeReader(stream);
            while (reader.Read())
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "sheet")
                    sheets.Add(new Sheet(reader.GetAttribute("name") ?? "", reader.GetAttribute("state") ?? "visible"));
        }
        catch (XmlException e)
        {
            problems.Add(new(null, XmlProblem(part, e)));
        }
        return new Workbook(sheets);
    }

    // ---- relationships -----------------------------------------------------------------------------------------------

    private sealed record Relationship(string Type, string Target, bool External);

    private void ReadRelationships(string part, Stream stream, List<(string, Relationship)> into, List<ReportTemplateProblem> problems)
    {
        try
        {
            using var reader = SafeReader(stream);
            while (reader.Read())
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Relationship")
                    into.Add((part, new Relationship(
                        reader.GetAttribute("Type") ?? "", reader.GetAttribute("Target") ?? "",
                        string.Equals(reader.GetAttribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase))));
        }
        catch (XmlException e)
        {
            problems.Add(new(null, XmlProblem(part, e)));
        }
    }

    private static void CheckRelationship(string part, Relationship item, List<ReportTemplateProblem> problems)
    {
        if (RefusedRelationships.FirstOrDefault(r => item.Type.EndsWith(r, StringComparison.OrdinalIgnoreCase)) is { } refused)
        {
            problems.Add(new(null, $"'{part}' refers to content that is not allowed ({refused.TrimStart('/')})."));
            return;
        }
        if (!item.External) return;

        // A link that a person may click is fine. Anything the program would fetch or open itself is not.
        var isHyperlink = item.Type.EndsWith("/hyperlink", StringComparison.OrdinalIgnoreCase);
        var safe = isHyperlink && Uri.TryCreate(item.Target, UriKind.Absolute, out var uri)
                   && SafeLinkSchemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase);
        if (!safe)
            problems.Add(new(null, isHyperlink
                ? $"'{part}' has a link that is not an http, https or mail address."
                : $"'{part}' refers to a file or address outside the template, which is not allowed."));
    }

    // ---- unpacking with a count --------------------------------------------------------------------------------------

    private sealed class Budget(long maximum)
    {
        public long Used { get; set; }
        public long Maximum { get; } = maximum;
    }

    /// <summary>Counts what really comes out of an entry and stops at the limits, whatever the zip file says about its sizes.</summary>
    private sealed class CountingStream(Stream inner, Budget budget, long compressedLength, int maxRatio, string part) : Stream
    {
        private long _entryBytes;

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override int Read(Span<byte> buffer) => Count(inner.Read(buffer));

        private int Count(int read)
        {
            if (read <= 0) return read;
            _entryBytes += read;
            budget.Used += read;
            ExcelLimits.Enforce("MaxTemplateUncompressedBytes", budget.Used, budget.Maximum);
            if (_entryBytes > RatioCheckFromBytes && _entryBytes / (double)Math.Max(1, compressedLength) > maxRatio)
                throw new ReportLimitExceededException($"MaxTemplateCompressionRatio ('{Printable(part)}')",
                    (long)(_entryBytes / (double)Math.Max(1, compressedLength)), maxRatio);
            return read;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}
