using System.Net;
using Borderland.Dreams.Storage.Bunny;
using Microsoft.Extensions.Options;

namespace Borderland.Dreams.Tests;

public class BunnyStorageClientTests
{
    [Theory]
    [InlineData("image/jpeg", ".jpg")]
    [InlineData("image/png", ".png")]
    [InlineData("image/webp", ".webp")]
    public async Task UploadAsyncSendsProvidedContentTypeAndOriginalBytes(
        string contentType,
        string extension)
    {
        var handler = new CapturingHandler();
        using var httpClient = new HttpClient(handler);
        var client = new BunnyStorageClient(
            httpClient,
            Options.Create(new BunnyStorageOptions
            {
                StorageApiBaseUrl = "https://storage.bunnycdn.com",
                StorageZoneName = "dreams",
                AccessKey = "test-key"
            }));
        byte[] content = [1, 2, 3, 4];

        await client.UploadAsync($"cloud/123{extension}", content, contentType);

        Assert.Equal(contentType, handler.ContentType);
        Assert.Equal(content, handler.Content);
        Assert.Equal(
            $"https://storage.bunnycdn.com/dreams/cloud/123{extension}",
            handler.RequestUri?.AbsoluteUri);
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public string? ContentType { get; private set; }
        public byte[]? Content { get; private set; }
        public Uri? RequestUri { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            ContentType = request.Content?.Headers.ContentType?.MediaType;
            Content = request.Content is null
                ? null
                : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.Created);
        }
    }
}
