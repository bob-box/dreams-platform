namespace Borderland.Dreams.Storage.Bunny;

/// <summary>
/// Settings for storing dream images in a Bunny Storage zone and serving them through its linked Pull Zone,
/// which optimizes and resizes them. See the <see href="https://bunny.net/docs/storage/http">Storage HTTP API</see>,
/// <see href="https://bunny.net/docs/optimizer/automatic-optimization">Automatic Optimization</see> and
/// <see href="https://bunny.net/docs/optimizer/dynamic-images/overview">Dynamic Images API</see>.
/// </summary>
/// <remarks>
/// Set as environment variables with a double underscore, for example <c>BunnyStorage__AccessKey</c>.
/// The resize parameters need the Optimizer's Dynamic Images API and "vary cache by query string" on the Pull Zone,
/// so each size gets its own cached rendition.
/// </remarks>
public sealed class BunnyStorageOptions
{
    public const string SectionName = "BunnyStorage";

    /// <summary>
    /// HTTPS Storage API endpoint of the zone's primary region, for example "https://storage.bunnycdn.com". 
    /// Used for uploads and deletes.
    /// </summary>
    public string StorageApiBaseUrl { get; set; } = string.Empty;

    /// <summary>Name of the Storage Zone that holds the images.</summary>
    public string StorageZoneName { get; set; } = string.Empty;

    /// <summary>The zone password. Secret: keep it out of source control.</summary>
    public string AccessKey { get; set; } = string.Empty;

    /// <summary>HTTPS hostname of the linked Pull Zone. Used to build the public image URLs.</summary>
    public string CdnBaseUrl { get; set; } = string.Empty;
}