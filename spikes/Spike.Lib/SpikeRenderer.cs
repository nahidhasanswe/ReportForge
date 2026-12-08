using System.Dynamic;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.Razor.RuntimeCompilation;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

namespace Spike.Lib;

public static class SpikeSetup
{
    internal const string Prefix = "/__reports__";

    public static IServiceCollection AddSpikeReports(this IServiceCollection services, string reportsRoot)
    {
        var mvc = services.AddControllersWithViews();
#pragma warning disable ASPDEPR003 // deliberate: isolated here, see solution plan 2.1
        mvc.AddRazorRuntimeCompilation(o => o.FileProviders.Add(
            new PrefixedFileProvider(Prefix, new PhysicalFileProvider(reportsRoot))));
#pragma warning restore ASPDEPR003
        services.AddSingleton<SpikeRenderer>();
        return services;
    }
}

public sealed class SpikeRenderer(IServiceScopeFactory scopes)
{
    public async Task<string> RenderAsync(string reportPath, string json)
    {
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        var http = new DefaultHttpContext { RequestServices = sp };
        var actionContext = new ActionContext(http, new RouteData(), new ActionDescriptor());

        var result = sp.GetRequiredService<IRazorViewEngine>()
            .GetView(null, $"{SpikeSetup.Prefix}/{reportPath}", isMainPage: true);
        if (!result.Success)
            throw new FileNotFoundException("Not found: " + string.Join(", ", result.SearchedLocations));

        var modelType = ModelTypeOf(((RazorView)result.View).RazorPage.GetType());
        object? model = modelType == typeof(object)
            ? ToDynamic(JsonDocument.Parse(json).RootElement)
            : JsonSerializer.Deserialize(json, modelType, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        await using var writer = new StringWriter();
        var viewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = model };
        var tempData = new TempDataDictionary(http, sp.GetRequiredService<ITempDataProvider>());
        await result.View.RenderAsync(new ViewContext(actionContext, result.View, viewData, tempData, writer, new HtmlHelperOptions()));
        return writer.ToString();
    }

    private static Type ModelTypeOf(Type page)
    {
        for (var t = page; t is not null; t = t.BaseType)
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(RazorPage<>))
                return t.GetGenericArguments()[0];
        return typeof(object);
    }

    private static object? ToDynamic(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().Aggregate(new ExpandoObject(), (x, p) =>
        {
            ((IDictionary<string, object?>)x)[p.Name] = ToDynamic(p.Value);
            return x;
        }),
        JsonValueKind.Array => e.EnumerateArray().Select(ToDynamic).ToList(),
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.TryGetInt64(out var l) ? l : e.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };
}
