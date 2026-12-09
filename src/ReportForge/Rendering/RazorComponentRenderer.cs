using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AspNet.Core.ReportForge.Security;

namespace AspNet.Core.ReportForge.Rendering;

/// <summary>Renders registered, compiled <c>.razor</c> components with Blazor's <see cref="HtmlRenderer"/>.</summary>
internal sealed class RazorComponentRenderer(
    IServiceScopeFactory scopes, ILoggerFactory logs, ReportPathResolver paths, ComponentReports reports) : IReportRenderer
{
    private const string Extension = ".razor";
    private const string ModelName = "Model";

    public bool CanRender(string reportPath) => reportPath.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    public Task<RenderedReport> RenderAsync(string reportPath, object? model, RenderOptions options,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(reportPath, options, (component, modelType) =>
        {
            // A null model goes through the same check as for a .cshtml: a value type cannot be left at its default.
            if (modelType is not null) return DynamicJsonModelBinder.FromObject(modelType, model);
            return model is null
                ? null
                : throw new ReportModelException($"{component.Name} has no [Parameter] property named {ModelName}.");
        }, cancellationToken);

    public Task<RenderedReport> RenderFromJsonAsync(string reportPath, string json, RenderOptions options,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(reportPath, options, (component, modelType) =>
        {
            if (modelType is not null) return DynamicJsonModelBinder.FromJson(modelType, json, options.JsonBinding);
            if (IsEmptyObject(json)) return null;
            throw new ReportModelException($"{component.Name} has no [Parameter] property named {ModelName}.");
        }, cancellationToken);

    private async Task<RenderedReport> ExecuteAsync(string reportPath, RenderOptions options,
        Func<Type, Type?, object?> bindModel, CancellationToken cancellationToken)
    {
        var path = paths.Resolve(reportPath, Extension);
        var component = reports.Find(path) ?? throw new ReportNotFoundException(path);
        cancellationToken.ThrowIfCancellationRequested();

        var property = component.GetProperty(ModelName, BindingFlags.Public | BindingFlags.Instance);
        var modelType = property?.IsDefined(typeof(ParameterAttribute)) == true ? property.PropertyType : null;
        var parameters = new Dictionary<string, object?>();
        if (bindModel(component, modelType) is { } value) parameters[ModelName] = value;

        var tenant = Tenants.Validate(options.Tenant);
        // A component cannot be stopped, only left. Its services stay until it has finished with them.
        var work = RenderToHtmlAsync(component, parameters, tenant);
        _ = work.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);

        return new RenderedReport(await work.WaitAsync(cancellationToken), path);
    }

    private async Task<string> RenderToHtmlAsync(Type component, Dictionary<string, object?> parameters, string? tenant)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ReportRenderContext>().Tenant = tenant;
        await using var renderer = new HtmlRenderer(scope.ServiceProvider, logs);

        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = component.GetCustomAttribute<LayoutAttribute>() is { } layout
                ? await renderer.RenderComponentAsync<LayoutView>(InLayout(layout.LayoutType, component, parameters))
                : await renderer.RenderComponentAsync(component, ParameterView.FromDictionary(parameters));
            return root.ToHtmlString();
        });
    }

    // The HTML renderer does not apply @layout by itself.
    private static ParameterView InLayout(Type layout, Type component, Dictionary<string, object?> parameters)
    {
        RenderFragment content = builder =>
        {
            builder.OpenComponent(0, component);
            foreach (var (name, value) in parameters) builder.AddComponentParameter(1, name, value);
            builder.CloseComponent();
        };
        return ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(LayoutView.Layout)] = layout,
            [nameof(LayoutView.ChildContent)] = content,
        });
    }

    private static bool IsEmptyObject(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object && !document.RootElement.EnumerateObject().Any();
        }
        catch (JsonException ex)
        {
            throw new ReportModelException($"Invalid JSON for the report model: {ex.Message}", ex);
        }
    }
}
