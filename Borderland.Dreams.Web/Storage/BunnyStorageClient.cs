using System.Net;
using System.Net.Http.Headers;
using Borderland.Dreams.Interfaces;
using Microsoft.Extensions.Options;

namespace Borderland.Dreams.Storage.Bunny;

public sealed class BunnyStorageClient(HttpClient httpClient, IOptions<BunnyStorageOptions> options)
    : IImageStorageClient
{
    public Task UploadAsync(
        string storagePath,
        byte[] content,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return SendAsync(HttpMethod.Put, storagePath, body, "upload", false, cancellationToken);
    }

    // A missing file counts as deleted, so cleanup can safely be retried or run for files that never arrived.
    public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, storagePath, null, "delete", true, cancellationToken);

    // Sends one storage request and turns every expected failure into BunnyStorageException,
    // so callers only have one exception type to handle for network, timeout and HTTP errors.
    private async Task SendAsync(
        HttpMethod method,
        string storagePath,
        HttpContent? content,
        string operation,
        bool treatNotFoundAsSuccess,
        CancellationToken cancellationToken)
    {
        var settings = GetSettings();
        using var request = new HttpRequestMessage(method, GetStorageUri(settings, storagePath))
        {
            Content = content
        };
        request.Headers.TryAddWithoutValidation("AccessKey", settings.AccessKey);

        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode ||
                (treatNotFoundAsSuccess && response.StatusCode == HttpStatusCode.NotFound))
            {
                return;
            }

            throw new BunnyStorageException($"{operation} failed (HTTP {(int)response.StatusCode}).");
        }
        catch (HttpRequestException ex)
        {
            throw new BunnyStorageException($"{operation} could not be reached.", ex);
        }
        // HttpClient reports its own timeout as a cancellation. Only a cancelled caller token is a real cancellation.
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BunnyStorageException($"{operation} timed out.", ex);
        }
    }

    private BunnyStorageSettings GetSettings()
    {
        var value = options.Value;
        if (!Uri.TryCreate(value.StorageApiBaseUrl, UriKind.Absolute, out var apiBaseUri) ||
            apiBaseUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException($"{nameof(BunnyStorageOptions.StorageApiBaseUrl)} must be an HTTPS URL.");
        }

        if (string.IsNullOrWhiteSpace(value.StorageZoneName) || string.IsNullOrWhiteSpace(value.AccessKey))
            throw new InvalidOperationException($"{nameof(BunnyStorageOptions.StorageZoneName)} and {nameof(BunnyStorageOptions.AccessKey)} configuration are required.");

        return new BunnyStorageSettings(apiBaseUri, value.StorageZoneName, value.AccessKey);
    }

    private static Uri GetStorageUri(BunnyStorageSettings settings, string storagePath)
    {
        var encodedPath = string.Join(
            '/',
            storagePath.Split('/').Select(Uri.EscapeDataString));
        var zone = Uri.EscapeDataString(settings.StorageZoneName);
        var baseUri = new Uri(settings.ApiBaseUri.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
        return new Uri(baseUri, $"{zone}/{encodedPath}");
    }

    private sealed record BunnyStorageSettings(Uri ApiBaseUri, string StorageZoneName, string AccessKey);
}
