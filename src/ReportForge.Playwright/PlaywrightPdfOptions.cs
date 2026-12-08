namespace AspNet.Core.ReportForge;

/// <summary>Settings specific to the Chromium converter. Shared PDF settings are in <see cref="ReportForgeOptions"/>.</summary>
public sealed class PlaywrightPdfOptions
{
    /// <summary>Extra command line arguments for Chromium.</summary>
    public IList<string> BrowserArguments { get; } = [];
}
