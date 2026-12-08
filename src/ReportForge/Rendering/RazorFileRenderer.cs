using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ReportForge.Compilation;

namespace ReportForge.Rendering;

/// <summary>Executes a compiled report outside of an HTTP request.</summary>
internal sealed class RazorFileRenderer(IServiceScopeFactory scopes, ITemplateCompiler compiler)
{
    /// <param name="relativePath">A path already checked by the path resolver.</param>
    /// <param name="bindModel">Creates the model once the template's model type is known.</param>
    /// <param name="cancellationToken">Cancels the render between its steps.</param>
    public async Task<string> RenderAsync(
        string relativePath, Func<Type, object?> bindModel, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var scope = scopes.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider, RequestAborted = cancellationToken };
        http.Items[ReportViewLocationExpander.FolderKey] = FolderOf(relativePath);
        var actionContext = new ActionContext(http, new RouteData(), new ActionDescriptor());

        try
        {
            var template = compiler.Compile(relativePath, actionContext);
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
            return writer.ToString();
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
         select new ReportDiagnostic(failure.SourceFilePath, message.StartLine, message.StartColumn, message.Message ?? ""))
        .ToList();
}
