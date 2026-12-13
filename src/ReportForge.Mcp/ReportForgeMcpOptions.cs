namespace AspNet.Core.ReportForge;

/// <summary>Settings for the report tools endpoint mapped by <c>MapReportForgeMcp</c>.</summary>
public sealed class ReportForgeMcpOptions
{
    /// <summary>
    /// Lets the endpoint answer outside the Development environment and to callers that are not on this machine.
    /// It takes effect only for an endpoint that has an authorization policy (for example
    /// <c>MapReportForgeMcp().RequireAuthorization("MyPolicy")</c>); the application fails to start otherwise.
    /// Outside Development, requests must also use HTTPS, and a browser's Origin must match the host.
    /// Default: <c>false</c>, which keeps the endpoint to Development and this machine.
    /// </summary>
    public bool AllowOutsideDevelopment { get; set; }

    /// <summary>
    /// Lets the tools that change Excel templates (<c>edit_excel_cells</c>, <c>upload_excel_template</c>) write files.
    /// They also need <c>StudioAllowEditing</c> and the Development environment, and <see cref="AllowOutsideDevelopment"/>
    /// never turns them on. Default: <c>false</c>, which keeps every tool read-only.
    /// </summary>
    public bool AllowWrites { get; set; }
}
