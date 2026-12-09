using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Razor.RuntimeCompilation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using AspNet.Core.ReportForge.Discovery;
using AspNet.Core.ReportForge.Security;

namespace AspNet.Core.ReportForge.Compilation;

/// <summary>
/// Compiles templates with MVC's Razor runtime compilation, which is obsolete since .NET 10.
/// Every use of the obsolete API is in this file, so it can be replaced in one place.
/// </summary>
internal sealed class RuntimeRazorTemplateCompiler(IRazorViewEngine viewEngine) : ITemplateCompiler
{
    internal const string Prefix = "/__reports__";

    public static void Register(IServiceCollection services)
    {
        // Guard against registering the file provider and expander twice.
        if (services.Any(d => d.ServiceType == typeof(ITemplateCompiler))) return;
        services.AddSingleton<ITemplateCompiler, RuntimeRazorTemplateCompiler>();

        var mvc = services.AddControllersWithViews();
        services.Configure<RazorViewEngineOptions>(o => o.ViewLocationExpanders.Add(new ReportViewLocationExpander()));

#pragma warning disable ASPDEPR003
        mvc.AddRazorRuntimeCompilation();
        services.AddOptions<MvcRazorRuntimeCompilationOptions>().Configure<ReportPathResolver, ReportFileWatcher, IOptions<ReportForgeOptions>, IHostEnvironment>(
            (options, paths, watcher, settings, host) =>
        {
            if (!Directory.Exists(paths.Root))
                throw new DirectoryNotFoundException($"ReportForge reports directory '{paths.Root}' does not exist.");
            Func<string, IChangeToken> watch = settings.Value.ReloadMode == TemplateReloadMode.OnDemand
                ? path => new PolledFileChangeToken(Path.Combine(paths.Root, path.TrimStart('/')))
                : watcher.Watch;
            // Razor names a view by its place below the content root when it has one, and looks for _ViewStart there.
            var below = Path.GetRelativePath(host.ContentRootPath, paths.Root).Replace(Path.DirectorySeparatorChar, '/');
            var hostPrefix = below is "." || below.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(below)
                ? null
                : "/" + below;
            options.FileProviders.Add(new PrefixedFileProvider(Prefix, new PhysicalFileProvider(paths.Root), watch, hostPrefix));
        });
#pragma warning restore ASPDEPR003
    }

    public CompiledTemplate Compile(string relativePath, ActionContext actionContext)
    {
        var result = viewEngine.GetView(executingFilePath: null, $"{Prefix}/{relativePath}", isMainPage: true);
        if (!result.Success) throw new ReportNotFoundException(relativePath);

        var page = ((RazorView)result.View).RazorPage;
        return new CompiledTemplate(result.View, ModelTypeOf(page.GetType()));
    }

    private static Type ModelTypeOf(Type pageType)
    {
        for (var type = pageType; type is not null; type = type.BaseType)
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(RazorPage<>))
                return type.GetGenericArguments()[0];
        return typeof(object);
    }
}
