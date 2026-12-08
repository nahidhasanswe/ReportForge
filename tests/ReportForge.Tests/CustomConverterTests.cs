using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace AspNet.Core.ReportForge.Tests;

/// <summary>A converter written outside the library only has to produce bytes.</summary>
public sealed class CustomConverterTests : IAsyncLifetime
{
    private readonly ReportFixture _fixture = new();

    public Task InitializeAsync() => _fixture.InitializeAsync();
    public Task DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task Streaming_works_without_the_converter_implementing_it()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddReportForge(o => o.ReportsDirectory = _fixture.Root).Services
            .AddSingleton<IPdfConverter, BytesOnly>();
        await using var app = builder.Build();
        var destination = new MemoryStream();

        await app.Services.GetRequiredService<IReportEngine>().RenderPdfToStreamAsync("ByName.cshtml", destination);

        Assert.Equal([1, 2, 3], destination.ToArray());
    }

    private sealed class BytesOnly : IPdfConverter
    {
        public Task<byte[]> ConvertAsync(PdfConversionRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult<byte[]>([1, 2, 3]);
    }
}
