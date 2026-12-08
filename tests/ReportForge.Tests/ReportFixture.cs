using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AspNet.Core.ReportForge.Tests;

public record Line(string Item, int Qty, decimal Price);
public enum Status { Draft, Paid }
public record Invoice(string Number, Status Status, List<Line> Lines);

/// <summary>A throwaway reports directory plus a real host using it.</summary>
public sealed class ReportFixture : IAsyncLifetime
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("reportforge-");
    private WebApplication _app = null!;

    public string Root => Path.Combine(_temp.FullName, "Reports");
    public IReportEngine Engine => _app.Services.GetRequiredService<IReportEngine>();
    public IServiceProvider Services => _app.Services;
    public Action<ReportForgeOptions>? Configure { get; init; }

    public void Write(string relativePath, string content)
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public Task InitializeAsync()
    {
        Write("_ViewImports.cshtml", "@using AspNet.Core.ReportForge.Tests\n");
        Write("_ViewStart.cshtml", "@{ ViewData[\"Start\"] = \"view-start\"; }\n");
        Write("_Layouts/_Main.cshtml",
            "<main data-start=\"@ViewData[\"Start\"]\">@RenderBody()</main><aside>@await RenderSectionAsync(\"Extra\", required: false)</aside>");
        Write("_Partials/_Stamp.cshtml", "<i>shared-stamp</i>");
        Write("Invoice/_Local.cshtml", "<i>local-partial</i>");
        Write("Invoice/Invoice.cshtml", """
            @model Invoice
            @{ Layout = "../_Layouts/_Main.cshtml"; }
            @section Extra { <b>section-content</b> }
            <h1>@Model.Number @Model.Status</h1>
            <p>Total: @Model.Lines.Sum(l => l.Qty * l.Price)</p>
            @await Html.PartialAsync("_Local.cshtml")
            """);
        Write("ByName.cshtml", """
            @{ Layout = "_Main"; }
            @await Html.PartialAsync("_Stamp")
            """);
        Write("Dynamic.cshtml", """
            <h1>@Model.title</h1>
            <p>@Model.total</p>
            <ul>@foreach (var item in Model.items) { <li>@item.name x @item.qty</li> }</ul>
            """);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ReportFixture).Assembly.GetName().Name,
            ContentRootPath = _temp.FullName
        });
        builder.Logging.ClearProviders();
        builder.Services.AddReportForge(Configure);
        _app = builder.Build();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        _temp.Delete(recursive: true);
    }
}
