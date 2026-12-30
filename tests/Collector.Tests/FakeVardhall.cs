using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Tests;

/// <summary>Takes every upload, like the hub does. The real one is in the tests of the hub.</summary>
internal sealed class FakeVardhall : HttpMessageHandler
{
    private static readonly Guid _upload = new("018f3f5e-5d0a-7c44-9f3b-5a7c1f0e2d11");

    public List<HttpRequestMessage> Requests { get; } = [];

    /// <summary>The SBOMs received, uncompressed.</summary>
    public List<byte[]> Uploads { get; } = [];

    /// <summary>What it says about an import, one answer for each question. The last one is repeated.</summary>
    public Queue<ImportState> ImportStates { get; } = new([ImportState.Completed]);

    /// <summary>What it tells the sender of an SBOM.</summary>
    public IReadOnlyList<string> Notes { get; set; } = [];

    /// <summary>Answers instead of the fake when it returns something.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage?> Override { get; set; } = _ => null;

    public static HttpResponseMessage Refuse(HttpStatusCode status, string reason) => new(status) { Content = JsonContent.Create(new { reason }) };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        if (Override(request) is { } response)
        {
            return response;
        }

        if (request.Method == HttpMethod.Get)
        {
            Assert.Equal($"/api/v1/uploads/{_upload}", request.RequestUri!.AbsolutePath);
            var state = ImportStates.Count > 1 ? ImportStates.Dequeue() : ImportStates.Peek();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new UploadProgress { State = state }, VardhallJsonContext.Default.UploadProgress) };
        }

        Assert.Equal("/api/v1/uploads", request.RequestUri!.AbsolutePath);
        Assert.Equal(["gzip"], request.Content!.Headers.ContentEncoding);
        using var content = new MemoryStream();
        using (var gzip = new GZipStream(await request.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), CompressionMode.Decompress))
        {
            await gzip.CopyToAsync(content, cancellationToken).ConfigureAwait(false);
        }

        Uploads.Add(content.ToArray());
        return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = JsonContent.Create(new UploadReceipt { Id = _upload, Notes = Notes }, VardhallJsonContext.Default.UploadReceipt) };
    }
}
