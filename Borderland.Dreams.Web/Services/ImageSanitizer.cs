using Borderland.Dreams.Exceptions;
using ImageMagick;

namespace Borderland.Dreams.Services;

public sealed record SanitizedImage(byte[] Content, string Extension, string ContentType);

public sealed class ImageSanitizer(long maxDecodedPixels = ImageSanitizer.DefaultMaxDecodedPixels)
{
    public const long DefaultMaxDecodedPixels = 40_000_000;
    public const int MaxInputInMB = 5;
    public const long MaxInputBytes = MaxInputInMB * 1024 * 1024;
    public const long MaxRequestBytes = 105 * 1024 * 1024;

    // Limits decoding to one image at a time because ImageMagick uses a lot of memory.
    private readonly SemaphoreSlim processingSlot = new(1, 1);

    /// <summary>
    /// Validates the upload as a still JPEG, PNG, or WebP and then strips its metadata.
    /// Stripping requires re-encoding, so JPEG and WebP files may be recompressed.
    /// </summary>
    public async Task<SanitizedImage> SanitizeAsync(
        Stream input,
        CancellationToken cancellationToken = default)
    {
        var bytes = await ReadWithLimitAsync(input, cancellationToken);

        await processingSlot.WaitAsync(cancellationToken);
        try
        {
            // Validates first so invalid or oversized images are rejected before the expensive re-encode.
            Validate(bytes);
            var processedImage = RemoveMetadata(bytes);
            return processedImage;
        }
        catch (MagickException ex)
        {
            throw new ImageValidationException("The file is not a valid supported still image.", ex);
        }
        finally
        {
            processingSlot.Release();
        }
    }

    /// <summary>
    /// Reads the stream into memory and aborts as soon as it exceeds the size limit,
    /// so a huge upload is never fully buffered.
    /// </summary>
    private static async Task<byte[]> ReadWithLimitAsync(Stream input, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];

        while (true)
        {
            var bytesRead = await input.ReadAsync(chunk, cancellationToken);
            if (bytesRead == 0)
                break;

            if (buffer.Length + bytesRead > MaxInputBytes)
                throw new ImageValidationException($"Each image must be smaller than {MaxInputInMB} MB.");

            await buffer.WriteAsync(chunk.AsMemory(0, bytesRead), cancellationToken);
        }

        return buffer.ToArray();
    }

    /// <summary>
    /// Checks frame count, format and dimensions from the headers only (Ping),
    /// so the pixel data is never decoded for a file that will be rejected.
    /// </summary>
    private void Validate(byte[] input)
    {
        using var probe = new MagickImageCollection();
        probe.Ping(input);

        EnsureSingleFrame(probe);

        var image = probe[0];
        ValidateFormat(image.Format);
        ValidateDimensions(image.Width, image.Height);
    }

    /// <summary>
    /// Decodes the image, drops EXIF/XMP/IPTC/8BIM profiles and re-encodes it in its original format.
    /// Metadata can contain private data such as GPS location.
    /// </summary>
    private static SanitizedImage RemoveMetadata(byte[] input)
    {
        using var images = new MagickImageCollection();
        images.Read(input);

        // Defensive re-check, because Ping and a full decode can disagree on frame count for some files.
        EnsureSingleFrame(images);

        var image = images[0];
        var format = image.Format;

        // Applies the EXIF rotation to the pixels first, otherwise the image would be sideways once EXIF is removed.
        image.AutoOrient();
        image.RemoveProfile("exif");
        image.RemoveProfile("xmp");
        image.RemoveProfile("iptc");
        image.RemoveProfile("8bim");

        // Maximum quality keeps the recompression loss as small as possible.
        if (format is MagickFormat.Jpeg or MagickFormat.WebP)
            image.Quality = 100;

        using var output = new MemoryStream();
        image.Write(output, format);

        var (extension, contentType) = GetFileType(format);
        return new SanitizedImage(output.ToArray(), extension, contentType);
    }

    private static void EnsureSingleFrame(MagickImageCollection images)
    {
        if (images.Count != 1)
            throw new ImageValidationException("Animated images are not supported.");
    }

    private static void ValidateFormat(MagickFormat format)
    {
        if (format is not (MagickFormat.Jpeg or MagickFormat.Png or MagickFormat.WebP))
            throw new ImageValidationException("Upload a still JPEG, PNG, or WebP image.");
    }

    /// <summary>
    /// Guards against decompression bombs: a small file can decode to a huge amount of memory.
    /// </summary>
    private void ValidateDimensions(uint width, uint height)
    {
        if ((long)width * height > maxDecodedPixels)
            throw new ImageValidationException("The image dimensions are too large.");
    }

    private static (string Extension, string ContentType) GetFileType(MagickFormat format) =>
        format switch
        {
            MagickFormat.Jpeg => (".jpg", "image/jpeg"),
            MagickFormat.Png => (".png", "image/png"),
            MagickFormat.WebP => (".webp", "image/webp"),
            _ => throw new ImageValidationException("Upload a still JPEG, PNG, or WebP image.")
        };
}