using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewEngines;

namespace AspNet.Core.ReportForge.Compilation;

/// <summary>A compiled report: the view to execute and the type its <c>@model</c> declares.</summary>
internal sealed record CompiledTemplate(IView View, Type ModelType);

/// <summary>The only seam that knows how templates are compiled.</summary>
internal interface ITemplateCompiler
{
    /// <param name="relativePath">A path already checked by the path resolver.</param>
    /// <param name="actionContext">Context whose services the view is created from.</param>
    CompiledTemplate Compile(string relativePath, ActionContext actionContext);
}
