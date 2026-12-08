namespace AspNet.Core.ReportForge;

/// <summary>Installs the Chromium build that matches this version of the library.</summary>
public static class ReportForgeBrowser
{
    /// <summary>Downloads Chromium. Does nothing if it is already installed.</summary>
    /// <param name="withSystemDependencies">Also install operating system libraries (Linux; needs root).</param>
    /// <returns>The installer's exit code; 0 means success.</returns>
    public static int Install(bool withSystemDependencies = false) => Microsoft.Playwright.Program.Main(
        withSystemDependencies ? ["install", "--with-deps", "chromium"] : ["install", "chromium"]);
}
