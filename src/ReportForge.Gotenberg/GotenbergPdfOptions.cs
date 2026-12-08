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
}
