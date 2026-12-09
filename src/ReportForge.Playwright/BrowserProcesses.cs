using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace AspNet.Core.ReportForge.Pdf;

/// <summary>
/// The operating system processes behind a browser: the browser and the Playwright driver that started it. A hung
/// browser is ended through these, as closing it politely would wait for it and disposing Playwright does not end it.
/// </summary>
internal sealed class BrowserProcesses
{
    private readonly ProcessHandle? _browser;
    private readonly ProcessHandle? _driver;

    private BrowserProcesses(ProcessHandle? browser, ProcessHandle? driver) => (_browser, _driver) = (browser, driver);

    /// <summary>Asks the new browser for its process id. Null, with a warning, if that does not work.</summary>
    public static async Task<BrowserProcesses?> RecordAsync(IBrowser browser, ILogger logger)
    {
        try
        {
            var session = await browser.NewBrowserCDPSessionAsync();
            var info = await session.SendAsync("SystemInfo.getProcessInfo").WaitAsync(TimeSpan.FromSeconds(5));
            await session.DetachAsync();
            var pid = info!.Value.GetProperty("processInfo").EnumerateArray()
                .First(p => p.GetProperty("type").GetString() == "browser").GetProperty("id").GetInt32();
            return new BrowserProcesses(ProcessHandle.Of(pid), ParentOf(pid) is { } parent ? ProcessHandle.Of(parent) : null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The processes of Chromium could not be found; if it hangs, it will not be ended by force.");
            return null;
        }
    }

    /// <summary>Ends the driver and the browser, and what they started. Processes that are gone are left alone.</summary>
    public void Kill(ILogger logger)
    {
        if (_browser is null && _driver is null) return;
        logger.LogWarning("Chromium did not close; ending its processes.");
        // The driver's tree includes the browser; the browser is ended too in case it was not the driver's child.
        _driver?.Kill();
        _browser?.Kill();
    }

    // The driver is the parent of the browser it launched. Windows has no cheap way to ask: there the browser's own
    // tree is ended, and Playwright's disposal has to do the rest.
    private static int? ParentOf(int pid)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return null;
            if (OperatingSystem.IsLinux())
            {
                // "pid (name) state ppid ..."; the name may contain spaces and brackets.
                var stat = File.ReadAllText($"/proc/{pid}/stat");
                var parent = int.Parse(stat[(stat.LastIndexOf(')') + 2)..].Split(' ')[1], CultureInfo.InvariantCulture);
                return parent > 1 ? parent : null;
            }
            using var ps = Process.Start(new ProcessStartInfo("ps", ["-o", "ppid=", "-p", pid.ToString(CultureInfo.InvariantCulture)])
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
            });
            var text = ps?.StandardOutput.ReadToEnd().Trim();
            ps?.WaitForExit();
            return int.TryParse(text, CultureInfo.InvariantCulture, out var ppid) && ppid > 1 ? ppid : null;
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or FormatException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>A process and when it started, so that a number the system has reused is not mistaken for it.</summary>
    private sealed record ProcessHandle(int Pid, DateTime Started)
    {
        public static ProcessHandle? Of(int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return new ProcessHandle(pid, process.StartTime);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                return null;
            }
        }

        public void Kill()
        {
            try
            {
                using var process = Process.GetProcessById(Pid);
                if (process.StartTime == Started && !process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                // Already gone.
            }
        }
    }
}
