namespace AspNet.Core.ReportForge.Pdf;

/// <summary>How to reach Gotenberg. It receives complete reports with their data: use a private network or HTTPS.</summary>
public sealed class GotenbergPdfOptions
{
    /// <summary>The server, for example <c>http://gotenberg:3000</c>.</summary>
    public Uri? BaseAddress { get; set; }

    /// <summary>User name, when the server runs with <c>--api-enable-basic-auth</c>.</summary>
    public string? Username { get; set; }

    /// <summary>Password for <see cref="Username"/>. Keep it in secret configuration.</summary>
    public string? Password { get; set; }

    /// <summary>
    /// Permits renders that ask for JavaScript. Off by default: a script can send the page anywhere the server can
    /// reach and have that printed, and <c>AllowedHosts</c> cannot stop it. Turn it on only after restricting the
    /// server itself, with its <c>--chromium-allow-list</c> or deny list.
    /// </summary>
    public bool AllowJavaScript { get; set; }
}
