namespace AspNet.Core.ReportForge;

/// <summary>HTML ready to be turned into a PDF.</summary>
/// <param name="Html">The rendered report.</param>
/// <param name="ReportPath">Normalised path of the template, relative to the reports directory; relative asset URLs start from its folder.</param>
/// <param name="Options">Settings for this document.</param>
public sealed record PdfConversionRequest(string Html, string ReportPath, PdfRenderOptions Options);

/// <summary>Turns rendered HTML into a PDF. Register your own implementation to replace Chromium.</summary>
public interface IPdfConverter
{
    /// <summary>Creates the PDF.</summary>
    /// <exception cref="ReportPdfException">The PDF could not be produced.</exception>
    Task<byte[]> ConvertAsync(PdfConversionRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates the PDF and writes it to <paramref name="destination"/>, which is left open. Implement this to
    /// avoid building the whole document in memory; by default it writes the result of <see cref="ConvertAsync"/>.
    /// </summary>
    /// <exception cref="ReportPdfException">The PDF could not be produced.</exception>
    async Task ConvertToStreamAsync(
        PdfConversionRequest request, Stream destination, CancellationToken cancellationToken = default)
    {
        var pdf = await ConvertAsync(request, cancellationToken);
        await destination.WriteAsync(pdf, cancellationToken);
    }
}
