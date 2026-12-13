namespace AspNet.Core.ReportForge;

/// <summary>
/// Settings for Excel reports. Every limit is on by default, and a request over one fails before a workbook is built.
/// The reports directory itself is set in <see cref="ReportForgeOptions"/>.
/// </summary>
public sealed class ExcelReportOptions
{
    /// <summary>
    /// Workbooks made at the same time. Each holds the whole workbook in memory: allow about 8 KB per row at 10 columns,
    /// times this number, for the largest report you expect. Default: half the processors, at least 1.
    /// </summary>
    public int MaxConcurrentRenders { get; set; } = Math.Max(1, Environment.ProcessorCount / 2);

    /// <summary>Time allowed for one render, unless <see cref="ExcelRenderOptions.Timeout"/> says otherwise. Default 30 seconds.</summary>
    public TimeSpan RenderTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a request waits for a free render slot before it fails with <see cref="ReportBusyException"/>. Default 10 seconds.</summary>
    public TimeSpan QueueWaitTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Most rows in one sheet of the result, counted before the workbook is built. Default 100,000. The workbook
    /// format allows 1,048,576.
    /// </summary>
    public int MaxRows { get; set; } = 100_000;

    /// <summary>
    /// Most rows (header included) in a streaming export, see <see cref="IExcelExportEngine"/>. Default 1,000,000. The workbook
    /// format allows 1,048,576. <see cref="MaxOutputBytes"/> applies as well.
    /// </summary>
    public int MaxStreamingRows { get; set; } = 1_000_000;

    /// <summary>
    /// Most bytes of sheet XML a streaming export writes, counted before compression (checked every 1,024 rows), so that very
    /// repetitive data cannot make a small file that is huge when opened. Default 1 GB. <see cref="MaxOutputBytes"/> limits the compressed file.
    /// </summary>
    public long MaxStreamingUncompressedBytes { get; set; } = 1L << 30;

    /// <summary>Most cells in the whole workbook. Default 1,500,000.</summary>
    public long MaxCells { get; set; } = 1_500_000;

    /// <summary>Most sheets in the result. Default 50.</summary>
    public int MaxSheets { get; set; } = 50;

    /// <summary>Largest workbook produced, in bytes. Default 50 MB.</summary>
    public long MaxOutputBytes { get; set; } = 50L * 1024 * 1024;

    /// <summary>Largest template file, in bytes. Default 10 MB.</summary>
    public long MaxTemplateBytes { get; set; } = 10L * 1024 * 1024;

    /// <summary>
    /// Most bytes a template may expand to when unpacked. A template is a zip file, and a small one can hold gigabytes.
    /// Default 200 MB.
    /// </summary>
    public long MaxTemplateUncompressedBytes { get; set; } = 200L * 1024 * 1024;

    /// <summary>Most files inside a template. Default 2,000.</summary>
    public int MaxTemplateEntries { get; set; } = 2_000;

    /// <summary>Largest ratio of unpacked to packed size for any file inside a template. Default 100.</summary>
    public int MaxTemplateCompressionRatio { get; set; } = 100;

    /// <summary>Largest JSON document used as a model, in bytes. Default 20 MB.</summary>
    public long MaxJsonBytes { get; set; } = 20L * 1024 * 1024;

    /// <summary>Deepest nesting of the JSON model. Default 64.</summary>
    public int MaxJsonDepth { get; set; } = 64;

    /// <summary>
    /// A render is refused while this share of the memory the process may use is already taken (0.85 is 85%), rather than
    /// risk running out. 0 turns the check off. Default 0.85.
    /// </summary>
    public double MemoryLoadRejectThreshold { get; set; } = 0.85;

    /// <summary>What to do with a <see cref="decimal"/> that Excel cannot hold exactly. See <see cref="DecimalPolicy"/>.</summary>
    public DecimalPolicy DecimalPolicy { get; set; } = DecimalPolicy.NumberOrText;

    /// <summary>How a <see cref="DateTimeOffset"/> is written. See <see cref="DateTimeOffsetPolicy"/>.</summary>
    public DateTimeOffsetPolicy DateTimeOffsetPolicy { get; set; } = DateTimeOffsetPolicy.PreserveWallClock;

    /// <summary>
    /// What happens to data that starts like a formula. Leave it at <see cref="FormulaInjectionPolicy.TreatAsText"/>
    /// unless you fully control the data.
    /// </summary>
    public FormulaInjectionPolicy FormulaInjection { get; set; } = FormulaInjectionPolicy.TreatAsText;

    /// <summary>
    /// Whether formulas are calculated when the workbook is made. Default false: Excel calculates them when the file is
    /// opened. Turn it on when something reads the values without Excel. Calculation costs time, and functions the
    /// library does not know leave the cell without a value.
    /// </summary>
    public bool EvaluateFormulasOnSave { get; set; }

    /// <summary>Rows of each sheet shown by the preview studio. Default 500.</summary>
    public int StudioPreviewRows { get; set; } = 500;

    /// <summary>Items of each list the studio preview builds before it stops. Default 200.</summary>
    public int StudioPreviewItems { get; set; } = 200;

    /// <summary>Largest studio preview, in bytes. Default 2 MB.</summary>
    public int StudioPreviewMaxBytes { get; set; } = 2 * 1024 * 1024;
}
