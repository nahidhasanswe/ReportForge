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
}
