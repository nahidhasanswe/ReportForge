using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Playwright;
using Spike.Lib;

if (args is ["install"]) return Microsoft.Playwright.Program.Main(["install", "chromium"]);

// usage: <reportsRoot> <outputDir>
var root = Path.GetFullPath(args[0]);
var output = Directory.CreateDirectory(args[1]).FullName;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddSpikeReports(root);
await using var app = builder.Build();
var renderer = app.Services.GetRequiredService<SpikeRenderer>();

var failures = 0;
void Check(string name, bool ok, string detail = "")
{
    if (!ok) failures++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}  {detail}");
}

var invoiceJson = """
    {"number":"INV-001","customer":"Acme","lines":[{"item":"Widget","qty":3,"price":19.99},{"item":"Gadget","qty":1,"price":5.00}]}
    """;
var typed = await renderer.RenderAsync("Invoice/Invoice.cshtml", invoiceJson);
Check("typed model from host assembly", typed.Contains("Total: 64.97"));
Check("layout + section", typed.Contains("data-layout=\"a4\"") && typed.Contains("Invoice.css"));
Check("partial", typed.Contains("data-partial=\"footer\""));
Check("_ViewImports + _ViewStart", typed.Contains("data-viewstart=\"yes\""));

var receipt = await renderer.RenderAsync("Receipt/Receipt.cshtml", """{"shop":"Corner","total":12.50,"items":["Tea","Bun"]}""");
Check("dynamic model", receipt.Contains("12.50") && receipt.Contains("<li>Bun</li>"));

var live = Path.Combine(root, "Receipt", "Live.cshtml");
await File.WriteAllTextAsync(live, "<p>version-one</p>");
Check("file added after startup", (await renderer.RenderAsync("Receipt/Live.cshtml", "{}")).Contains("version-one"));
await File.WriteAllTextAsync(live, "<p>version-two</p>");
await Task.Delay(1000);
Check("edit picked up without restart", (await renderer.RenderAsync("Receipt/Live.cshtml", "{}")).Contains("version-two"));
File.Delete(live);

try { await renderer.RenderAsync("Broken/Broken.cshtml", "{}"); Check("compile error surfaced", false); }
catch (Exception ex) when (ex is ICompilationException c)
{
    var m = c.CompilationFailures!.SelectMany(f => f!.Messages!).First()!;
    Check("compile error surfaced", m.StartLine == 2, $"line {m.StartLine}: {m.Message}");
}

Check("path guard: sibling folder", ReportPathResolver.Resolve(root, "../" + Path.GetFileName(root) + "-secret/x.css") is null);
Check("path guard: absolute path", ReportPathResolver.Resolve(root, "/etc/hosts") is null);

using var playwright = await Playwright.CreateAsync();
await using var browser = await playwright.Chromium.LaunchAsync();

static string PageSize(byte[] pdf) =>
    Regex.Match(Encoding.Latin1.GetString(pdf), @"/MediaBox\s*\[([^\]]*)\]").Groups[1].Value.Trim();

foreach (var (name, folder, html) in new[] { ("invoice", "Invoice", typed), ("receipt", "Receipt", receipt) })
{
    var routed = await SpikePdf.RoutedAsync(browser, root, folder, html);
    await File.WriteAllBytesAsync(Path.Combine(output, name + ".pdf"), routed.Pdf);
    Console.WriteLine($"\n{name} routed : {routed.Probe}  page=[{PageSize(routed.Pdf)}]");
    foreach (var line in routed.Log) Console.WriteLine("    " + line);
    if (name == "invoice")
    {
        Check("routed: CSS applied", routed.Probe.Contains("rgb(0, 90, 160)"));
        Check("routed: image loaded", routed.Probe.Contains("\"images\":[120]"));
        Check("routed: font loaded", routed.Probe.Contains("SpikeFont:loaded") || routed.Probe.Contains("SpikeFont\\\":loaded"));
        Check("routed: external host blocked", routed.Log.Any(l => l.StartsWith("blocked https://example.com")));
        Check("A4 page size", PageSize(routed.Pdf).StartsWith("0 0 59"));
        var old = await SpikePdf.FileBaseAsync(browser, root, folder, html);
        Console.WriteLine($"invoice file:// base (comparison): {old.Probe}");
    }
    else Check("80mm page width", PageSize(routed.Pdf).StartsWith("0 0 22"));
}

var many = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => SpikePdf.RoutedAsync(browser, root, "Invoice", typed)));
Check("20 concurrent PDFs (unthrottled)", many.All(r => r.Pdf.Length > 1000));

Console.WriteLine($"\n{failures} failure(s)");
return failures == 0 ? 0 : 1;
