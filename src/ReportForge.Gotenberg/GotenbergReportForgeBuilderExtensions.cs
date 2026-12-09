using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AspNet.Core.ReportForge;
using AspNet.Core.ReportForge.Assets;
using AspNet.Core.ReportForge.Pdf;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers the Gotenberg PDF converter.</summary>
public static class GotenbergReportForgeBuilderExtensions
{
    /// <summary>
    /// Produces PDFs on a Gotenberg server. Replaces any converter registered earlier.
    /// </summary>
    /// <param name="builder">The ReportForge builder.</param>
    /// <param name="baseAddress">The server, for example <c>http://gotenberg:3000</c>.</param>
    /// <param name="configure">Credentials, if the server asks for them.</param>
    public static IReportForgeBuilder AddGotenbergPdfConverter(
        this IReportForgeBuilder builder, string baseAddress, Action<GotenbergPdfOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseAddress);
        var services = builder.Services;

        var options = services.AddOptions<GotenbergPdfOptions>()
            .Configure(o => o.BaseAddress = new Uri(baseAddress.TrimEnd('/') + "/"));
        if (configure is not null) options.Configure(configure);
        options.Validate(o => o.BaseAddress is { IsAbsoluteUri: true, Scheme: "http" or "https" },
                "The Gotenberg address must be an http or https address.")
            .ValidateOnStart();

        services.AddHttpClient(nameof(GotenbergPdfConverter), (sp, client) =>
            {
                client.BaseAddress = sp.GetRequiredService<IOptions<GotenbergPdfOptions>>().Value.BaseAddress;
                client.Timeout = Timeout.InfiniteTimeSpan; // each document has its own limit
            })
            // A redirect would send the report and the password somewhere else. Connections are renewed now and then,
            // so that the client follows a server that moves to another address.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) });

        services.Replace(ServiceDescriptor.Singleton<IPdfConverter>(sp => new GotenbergPdfConverter(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(GotenbergPdfConverter)),
            sp.GetRequiredService<AssetInliner>(),
            sp.GetRequiredService<IOptions<ReportForgeOptions>>(),
            sp.GetRequiredService<IOptions<GotenbergPdfOptions>>(),
            new SemaphoreSlim(sp.GetRequiredService<IOptions<ReportForgeOptions>>().Value.MaxConcurrentPdfRenders),
            sp.GetRequiredService<ILogger<GotenbergPdfConverter>>())));
        return builder;
    }
}
