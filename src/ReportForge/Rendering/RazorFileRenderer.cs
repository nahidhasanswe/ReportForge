using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using AspNet.Core.ReportForge.Compilation;
using AspNet.Core.ReportForge.Security;

namespace AspNet.Core.ReportForge.Rendering;

/// <summary>Renders <c>.cshtml</c> templates from the reports directory, outside of an HTTP request.</summary>
internal sealed class RazorFileRenderer(IServiceScopeFactory scopes, ITemplateCompiler compiler, ReportPathResolver paths)
    : IReportRenderer
{
    private const string Extension = ".cshtml";

    public bool CanRender(string reportPath) => reportPath.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    public Task<RenderedReport> RenderAsync(string reportPath, object? model, RenderOptions options,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(reportPath, options, type => DynamicJsonModelBinder.FromObject(type, model), cancellationToken);

    public Task<RenderedReport> RenderFromJsonAsync(string reportPath, string json, RenderOptions options,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(reportPath, options, type => DynamicJsonModelBinder.FromJson(type, json, options.JsonBinding), cancellationToken);

    /// <param name="reportPath">As supplied by the caller; checked here.</param>
    /// <param name="options">Carries the tenant.</param>
    /// <param name="bindModel">Creates the model once the template's model type is known.</param>
    /// <param name="cancellationToken">Cancels the render between its steps.</param>
    private async Task<RenderedReport> ExecuteAsync(
        string reportPath, RenderOptions options, Func<Type, object?> bindModel, CancellationToken cancellationToken)
    {
        var tenant = Tenants.Validate(options.Tenant);
        var (requested, requestedFile) = paths.ResolveTemplate(reportPath, Extension, tenant);
        // Names can come from a request. The compiler and view lookup remember what they are asked for, even when
        // there is nothing there, so only existing files and tenant folders may reach them, in one spelling each.
        var file = paths.AsOnDisk(requestedFile) is { } found && File.Exists(Path.Combine(paths.Root, found))
            ? found
            : throw new ReportNotFoundException(requested);
        var relativePath = requestedFile == requested ? file
            // A replacement is at _Tenants/{key}/{report}.
            : paths.AsOnDisk(requested) ?? file.Split('/', 3)[2];
        if (Tenants.Contains(relativePath)) throw new ReportNotFoundException(requested);
        cancellationToken.ThrowIfCancellationRequested();

        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ReportRenderContext>().Tenant = tenant;
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider, RequestAborted = cancellationToken };
        http.Items[ReportViewLocationExpander.FolderKey] = FolderOf(relativePath);
        if (tenant is not null && paths.AsOnDisk($"{Tenants.Folder}/{tenant}") is { } folder
            && Directory.Exists(Path.Combine(paths.Root, folder)))
            http.Items[ReportViewLocationExpander.TenantKey] = folder[(folder.LastIndexOf('/') + 1)..];
        var actionContext = new ActionContext(http, new RouteData(), new ActionDescriptor());

        try
        {
            var template = compiler.Compile(file, actionContext);
            var viewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
            {
                Model = bindModel(template.ModelType)
            };
            var tempData = new TempDataDictionary(http, scope.ServiceProvider.GetRequiredService<ITempDataProvider>());

            await using var writer = new StringWriter();
            cancellationToken.ThrowIfCancellationRequested();
            await template.View.RenderAsync(
                new ViewContext(actionContext, template.View, viewData, tempData, writer, new HtmlHelperOptions()));
            cancellationToken.ThrowIfCancellationRequested();
            return new RenderedReport(writer.ToString(), relativePath);
        }
        catch (Exception ex) when (ex is ICompilationException compilation)
        {
            // Layouts and partials compile during rendering, so this covers them too.
            throw new ReportCompilationException(Diagnostics(compilation), ex);
        }
    }

    private static string FolderOf(string relativePath) => relativePath[..(relativePath.LastIndexOf('/') + 1)]
        .Replace("{", "{{").Replace("}", "}}");

    private static List<ReportDiagnostic> Diagnostics(ICompilationException exception) =>
        (from failure in exception.CompilationFailures ?? []
         where failure is not null
         from message in failure.Messages ?? []
         where message is not null
         // Report paths use "/" everywhere; the compiler reports "\" on Windows, which the studio could not match to a file.
         select new ReportDiagnostic(failure.SourceFilePath?.Replace('\\', '/'), message.StartLine, message.StartColumn, message.Message ?? ""))
        .ToList();
}
