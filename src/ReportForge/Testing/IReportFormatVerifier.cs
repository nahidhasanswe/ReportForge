namespace AspNet.Core.ReportForge.Testing;

/// <summary>What a format's verifier found. Errors fail the report; warnings are listed.</summary>
internal sealed record FormatVerification(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings);

/// <summary>Verifies the reports of one format other than HTML. The Excel package adds one.</summary>
internal interface IReportFormatVerifier
{
    ReportFormat Format { get; }

    Task<FormatVerification> VerifyAsync(
        ReportDescriptor report, string json, string? tenant, ReportVerifierOptions options, CancellationToken cancellationToken);
}
