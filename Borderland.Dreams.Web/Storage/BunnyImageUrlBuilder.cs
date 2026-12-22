using Microsoft.Extensions.Options;

namespace Borderland.Dreams.Storage.Bunny;

/// <summary>
/// Builds public CDN URLs for images stored in Bunny Storage.
/// Keeps the CDN address and the resize query format in one place, so views and other code
/// only deal with storage paths and never build URLs by hand.
/// </summary>
public sealed class BunnyImageUrlBuilder(IOptions<BunnyStorageOptions> options)
{
    /// <summary>
    /// Turns a storage path into an absolute HTTPS CDN URL, optionally with a requested size.
    /// The size is passed as query parameters, which Bunny's image optimization uses to resize
    /// on the fly, so the stored original is never changed.
    /// </summary>
    /// <param name="storagePath">The path as saved on the image, for example "my-cloud/3f2a9c.jpg". Each segment is URL-encoded.</param>
    /// <returns>The absolute URL as a string.</returns>
    /// <exception cref="InvalidOperationException">The configured CDN base URL is not an absolute HTTPS URL.</exception>
    public string Build(string storagePath, int? width = null, int? height = null)
    {
        // Example, with CdnBaseUrl = "https://images.example.com":
        //
        //   Build("my-cloud/3f2a9c.jpg")                 -> https://images.example.com/my-cloud/3f2a9c.jpg
        //   Build("my-cloud/3f2a9c.jpg", 1200)           -> https://images.example.com/my-cloud/3f2a9c.jpg?width=1200
        //   Build("my-cloud/3f2a9c.jpg", 120, 80)        -> https://images.example.com/my-cloud/3f2a9c.jpg?width=120&height=80

        var baseUrl = options.Value.CdnBaseUrl.TrimEnd('/') + "/";
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var cdnBaseUri) ||
            cdnBaseUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException($"{nameof(BunnyStorageOptions.CdnBaseUrl)} must be an HTTPS URL.");
        }

        var encodedPath = string.Join(
            '/',
            storagePath.Split('/').Select(Uri.EscapeDataString));
        var uri = new Uri(cdnBaseUri, encodedPath);
        var query = new List<string>();
        if (width.HasValue)
            query.Add($"width={width.Value}");
        if (height.HasValue)
            query.Add($"height={height.Value}");
        if (query.Count > 0)
            uri = new UriBuilder(uri) { Query = string.Join("&", query) }.Uri;

        return uri.AbsoluteUri;
    }
}
